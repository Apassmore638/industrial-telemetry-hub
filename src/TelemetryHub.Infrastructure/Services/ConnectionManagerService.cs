using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TelemetryHub.Core.Models;
using TelemetryHub.Core.Services;
using TelemetryHub.Infrastructure.Data;

namespace TelemetryHub.Infrastructure.Services;

public sealed class ConnectionManagerService : IHostedService, IDisposable
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IReadOnlyDictionary<ConnectionProtocol, ITelemetryConnector> _connectors;
    private readonly ILogger<ConnectionManagerService> _logger;
    private readonly ConcurrentDictionary<int, RuntimeEntry> _runtimes = new();

    public ConnectionManagerService(
        IServiceScopeFactory scopeFactory,
        IEnumerable<ITelemetryConnector> connectors,
        ILogger<ConnectionManagerService> logger)
    {
        _scopeFactory = scopeFactory;
        _connectors = connectors.ToDictionary(c => c.Protocol);
        _logger = logger;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<TelemetryDbContext>();
            await db.Database.EnsureCreatedAsync(cancellationToken);

            var autoStart = await db.Connections
                .AsNoTracking()
                .Where(c => c.AutoStart)
                .ToListAsync(cancellationToken);

            foreach (var conn in autoStart)
            {
                StartWorker(conn);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not auto-start persisted telemetry connections during startup.");
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        var tasks = new List<Task>();
        foreach (var entry in _runtimes.Values)
        {
            tasks.Add(StopEntryAsync(entry));
        }

        await Task.WhenAll(tasks);
    }

    public async Task<IReadOnlyList<ConnectionRuntimeStatusDto>> GetAllAsync(CancellationToken ct = default)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TelemetryDbContext>();
        var connections = await db.Connections.AsNoTracking().OrderBy(c => c.Id).ToListAsync(ct);

        return connections.Select(MapStatus).ToList();
    }

    public async Task<ConnectionRuntimeStatusDto> CreateAsync(ConnectionCreateRequest request, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.Name))
        {
            throw new ArgumentException("Connection name is required.");
        }

        if (string.IsNullOrWhiteSpace(request.DeviceId))
        {
            throw new ArgumentException("Target deviceId is required.");
        }

        if (!_connectors.TryGetValue(request.Protocol, out var connector))
        {
            throw new ArgumentException($"Unsupported protocol: {request.Protocol}.");
        }

        var validationError = connector.ValidateConfig(request.ConfigJson);
        if (validationError is not null)
        {
            throw new ArgumentException(validationError);
        }

        var entity = new TelemetryConnection
        {
            Name = request.Name.Trim(),
            Protocol = request.Protocol,
            DeviceId = request.DeviceId.Trim().ToLowerInvariant(),
            Plant = string.IsNullOrWhiteSpace(request.Plant) ? "plant-1" : request.Plant.Trim().ToLowerInvariant(),
            Cell = string.IsNullOrWhiteSpace(request.Cell) ? "cell-a" : request.Cell.Trim().ToLowerInvariant(),
            PollIntervalMs = Math.Clamp(request.PollIntervalMs, 250, 300_000),
            AutoStart = request.AutoStart,
            ConfigJson = request.ConfigJson,
            CreatedUtc = DateTimeOffset.UtcNow
        };

        using (var scope = _scopeFactory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TelemetryDbContext>();
            db.Connections.Add(entity);
            await db.SaveChangesAsync(ct);
        }

        if (entity.AutoStart)
        {
            StartWorker(entity);
        }

        return MapStatus(entity);
    }

    public async Task<ConnectionRuntimeStatusDto?> StartConnectionAsync(int id, CancellationToken ct = default)
    {
        TelemetryConnection? entity;
        using (var scope = _scopeFactory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TelemetryDbContext>();
            entity = await db.Connections.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct);
        }

        if (entity is null)
        {
            return null;
        }

        StartWorker(entity);
        return MapStatus(entity);
    }

    public async Task<ConnectionRuntimeStatusDto?> StopConnectionAsync(int id, CancellationToken ct = default)
    {
        TelemetryConnection? entity;
        using (var scope = _scopeFactory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TelemetryDbContext>();
            entity = await db.Connections.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct);
        }

        if (entity is null)
        {
            return null;
        }

        if (_runtimes.TryGetValue(id, out var entry))
        {
            await StopEntryAsync(entry);
        }

        return MapStatus(entity);
    }

    public async Task<bool> DeleteConnectionAsync(int id, CancellationToken ct = default)
    {
        if (_runtimes.TryRemove(id, out var entry))
        {
            await StopEntryAsync(entry);
            entry.DisposeCts();
        }

        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TelemetryDbContext>();
        var entity = await db.Connections.FindAsync([id], ct);
        if (entity is null)
        {
            return false;
        }

        db.Connections.Remove(entity);
        await db.SaveChangesAsync(ct);
        return true;
    }

    private void StartWorker(TelemetryConnection connection)
    {
        if (!_connectors.TryGetValue(connection.Protocol, out var connector))
        {
            return;
        }

        var entry = _runtimes.GetOrAdd(connection.Id, _ => new RuntimeEntry());
        lock (entry.Sync)
        {
            if (entry.Task is { IsCompleted: false })
            {
                return;
            }

            entry.Cts?.Dispose();
            entry.Cts = new CancellationTokenSource();
            var ct = entry.Cts.Token;
            entry.State = ConnectionState.Connecting;
            entry.LastError = null;

            entry.Task = Task.Run(async () =>
            {
                try
                {
                    await connector.RunAsync(
                        connection,
                        async (sample, token) =>
                        {
                            using var scope = _scopeFactory.CreateScope();
                            var telemetry = scope.ServiceProvider.GetRequiredService<TelemetryService>();
                            await telemetry.IngestAsync(sample, token);
                            entry.RecordSample();
                        },
                        (state, error) =>
                        {
                            entry.State = state;
                            entry.LastError = error;
                        },
                        ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    // Normal stop
                }
                catch (Exception ex)
                {
                    entry.State = ConnectionState.Faulted;
                    entry.LastError = ex.Message;
                    _logger.LogError(ex, "Unhandled failure in connector '{Name}'.", connection.Name);
                }
                finally
                {
                    if (ct.IsCancellationRequested)
                    {
                        entry.State = ConnectionState.Stopped;
                    }
                }
            }, CancellationToken.None);
        }
    }

    private static async Task StopEntryAsync(RuntimeEntry entry)
    {
        CancellationTokenSource? cts;
        Task? task;
        lock (entry.Sync)
        {
            cts = entry.Cts;
            task = entry.Task;
        }

        if (cts is not null)
        {
            try { cts.Cancel(); } catch { }
        }

        if (task is not null)
        {
            try { await task; } catch { }
        }

        entry.State = ConnectionState.Stopped;
    }

    private ConnectionRuntimeStatusDto MapStatus(TelemetryConnection c)
    {
        if (_runtimes.TryGetValue(c.Id, out var entry))
        {
            return new ConnectionRuntimeStatusDto(
                c.Id,
                c.Name,
                c.Protocol,
                c.DeviceId,
                c.Plant,
                c.Cell,
                c.PollIntervalMs,
                c.AutoStart,
                c.ConfigJson,
                entry.State,
                entry.LastError,
                entry.SamplesIngested,
                entry.LastSampleUtc);
        }

        return new ConnectionRuntimeStatusDto(
            c.Id,
            c.Name,
            c.Protocol,
            c.DeviceId,
            c.Plant,
            c.Cell,
            c.PollIntervalMs,
            c.AutoStart,
            c.ConfigJson,
            ConnectionState.Stopped,
            null,
            0,
            null);
    }

    public void Dispose()
    {
        foreach (var entry in _runtimes.Values)
        {
            try { entry.Cts?.Cancel(); } catch { }
            entry.DisposeCts();
        }
    }

    private sealed class RuntimeEntry
    {
        public object Sync { get; } = new();
        public CancellationTokenSource? Cts { get; set; }
        public Task? Task { get; set; }
        public volatile ConnectionState State = ConnectionState.Stopped;
        public string? LastError { get; set; }
        private long _samplesIngested;
        private long _lastSampleUtcTicks;

        public long SamplesIngested => Interlocked.Read(ref _samplesIngested);

        public DateTimeOffset? LastSampleUtc
        {
            get
            {
                var ticks = Interlocked.Read(ref _lastSampleUtcTicks);
                return ticks == 0 ? null : new DateTimeOffset(ticks, TimeSpan.Zero);
            }
        }

        public void RecordSample()
        {
            Interlocked.Increment(ref _samplesIngested);
            Interlocked.Exchange(ref _lastSampleUtcTicks, DateTimeOffset.UtcNow.Ticks);
        }

        public void DisposeCts()
        {
            lock (Sync)
            {
                Cts?.Dispose();
                Cts = null;
            }
        }
    }
}
