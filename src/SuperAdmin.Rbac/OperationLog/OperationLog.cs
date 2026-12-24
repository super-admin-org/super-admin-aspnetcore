using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SuperAdmin.Rbac.Authorization;
using SuperAdmin.Rbac.Data;
using SuperAdmin.Rbac.Domain;
using SuperAdmin.Rbac.Settings;

namespace SuperAdmin.Rbac.OperationLog;

/// <summary>Bounded in-memory queue between the request pipeline and the database writer.</summary>
internal sealed class OperationLogQueue
{
    private readonly Channel<SaOperationLog> _channel = Channel.CreateBounded<SaOperationLog>(
        new BoundedChannelOptions(10_000) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });

    public ChannelReader<SaOperationLog> Reader => _channel.Reader;

    public bool TryWrite(SaOperationLog entry) => _channel.Writer.TryWrite(entry);
}

/// <summary>Records write requests of signed-in admin users. Runs after the guard.</summary>
internal sealed class OperationLogMiddleware
{
    private readonly RequestDelegate _next;
    private readonly IOptionsMonitor<SuperAdminOptions> _options;
    private readonly OperationLogQueue _queue;
    private readonly SuperAdminRequestClassifier _classifier;
    private readonly TimeProvider _time;

    public OperationLogMiddleware(
        RequestDelegate next,
        IOptionsMonitor<SuperAdminOptions> options,
        OperationLogQueue queue,
        SuperAdminRequestClassifier classifier,
        TimeProvider time)
    {
        _next = next;
        _options = options;
        _queue = queue;
        _classifier = classifier;
        _time = time;
    }

    public async Task InvokeAsync(HttpContext context, IPanelSettings settings)
    {
        var o = _options.CurrentValue.OperationLog;
        var path = PathNormalizer.Normalize(context.Request.Path);
        if (!context.Items.TryGetValue(SuperAdminDefaults.SnapshotItemKey, out var item)
            || item is not AccessSnapshot user
            || !ShouldLog(o, await settings.GetAsync(context.RequestAborted), context, path)
            || _classifier.IsLogExcluded(path))
        {
            await _next(context);
            return;
        }

        string? input = null;
        try
        {
            input = await CaptureInputAsync(context.Request, o.MaxBodyBytes, context.RequestAborted);
        }
        catch (Exception) when (!context.RequestAborted.IsCancellationRequested)
        {
            input = "{\"_note\":\"input could not be read\"}";
        }

        var watch = Stopwatch.StartNew();
        var status = 500;
        try
        {
            await _next(context);
            status = context.Response.StatusCode;
        }
        finally
        {
            _queue.TryWrite(new SaOperationLog
            {
                UserId = user.UserId,
                UserName = Truncate(user.UserName, 190),
                Method = context.Request.Method.ToUpperInvariant(),
                Path = Truncate(context.Request.Path.Value ?? "/", 500)!,
                QueryString = Truncate(RedactQuery(context.Request.Query), 1000),
                Ip = context.Connection.RemoteIpAddress?.ToString(),
                UserAgent = Truncate(context.Request.Headers.UserAgent.ToString(), 500),
                Input = input,
                StatusCode = status,
                DurationMs = (int)Math.Min(int.MaxValue, watch.ElapsedMilliseconds),
                CreatedAt = _time.GetUtcNow().UtcDateTime,
            });
        }
    }

    /// <summary>The Panel settings decide when a choice was made there, else the <c>OperationLog</c> options.</summary>
    private bool ShouldLog(OperationLogOptions o, PanelSettings settings, HttpContext context, string path)
    {
        var method = context.Request.Method;
        if (settings.LogsMethod(method) is not bool chosen)
        {
            return o.Enabled && _classifier.ShouldLogMethod(method);
        }

        // "All" means pages, not the stylesheets and scripts they load.
        return chosen && !(HttpMethods.IsGet(method) && _classifier.IsAssetRequest(path, context.GetEndpoint()));
    }

    private async Task<string?> CaptureInputAsync(HttpRequest request, int maxBytes, CancellationToken ct)
    {
        if (request.ContentLength is > 0 && request.ContentLength > maxBytes)
        {
            return "{\"_note\":\"body too large to log\"}";
        }

        if (request.HasFormContentType)
        {
            var form = await request.ReadFormAsync(ct);
            var isSecret = SecretNames(request);
            var data = new JsonObject();
            var pairs = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var (key, value) in form)
            {
                if (key.Equals("__RequestVerificationToken", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                // Fields such as "Extra.key" and "Extra.value" of a list of keys and values.
                if (key.EndsWith(".key", StringComparison.OrdinalIgnoreCase))
                {
                    pairs[key[..^4]] = value.Select(v => v ?? "").ToList();
                }

                JsonNode? node = value.Count == 1 ? value[0] : new JsonArray(value.Select(v => (JsonNode?)v).ToArray());
                data[key] = Secrets.Clean(node, key, isSecret);
            }

            foreach (var (name, keys) in pairs)
            {
                var field = data.Select(d => d.Key).FirstOrDefault(k => k.Equals(name + ".value", StringComparison.OrdinalIgnoreCase));
                if (field is not null && data[field] is { } values && keys.Any(isSecret))
                {
                    data[field] = values is JsonArray list && list.Count == keys.Count
                        ? new JsonArray(list.Select((v, i) => (JsonNode?)(isSecret(keys[i]) ? Secrets.Mask : v?.DeepClone())).ToArray())
                        : Secrets.Mask;
                }
            }

            if (form.Files.Count > 0)
            {
                data["_files"] = new JsonArray(form.Files.Select(f => (JsonNode?)f.FileName).ToArray());
            }

            return data.Count == 0 ? null : data.ToJsonString(Secrets.Json);
        }

        if (request.ContentType?.Contains("json", StringComparison.OrdinalIgnoreCase) == true)
        {
            request.EnableBuffering(maxBytes);
            using var reader = new StreamReader(request.Body, leaveOpen: true);
            var body = await reader.ReadToEndAsync(ct);
            request.Body.Position = 0;
            if (body.Length == 0)
            {
                return null;
            }

            try
            {
                return Secrets.Clean(JsonNode.Parse(body), null, SecretNames(request))?.ToJsonString(Secrets.Json);
            }
            catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
            {
                return "{\"_note\":\"invalid json\"}";
            }
        }

        return null;
    }

    /// <summary>On the two-factor pages a field called <c>code</c> is a secret too.</summary>
    private Func<string, bool> SecretNames(HttpRequest request)
    {
        var codes = request.Path.Value?.Contains("two-factor", StringComparison.OrdinalIgnoreCase) == true;
        return name => _classifier.ShouldRedact(name) || (codes && name.Equals("code", StringComparison.OrdinalIgnoreCase));
    }

    private string? RedactQuery(IQueryCollection query)
    {
        if (query.Count == 0)
        {
            return null;
        }

        return "?" + string.Join("&", query.Select(q =>
            Uri.EscapeDataString(q.Key) + "=" + (_classifier.ShouldRedact(q.Key) && q.Value.ToString().Length > 0 ? Secrets.Mask : Uri.EscapeDataString(q.Value.ToString()))));
    }

    private static string? Truncate(string? value, int max) =>
        value is null ? null : value.Length <= max ? value : value[..max];
}

/// <summary>Writes queued log entries in batches to every <see cref="IOperationLogSink"/> and deletes old entries once a day.</summary>
internal sealed class OperationLogWriter : BackgroundService
{
    private readonly OperationLogQueue _queue;
    private readonly IServiceScopeFactory _scopes;
    private readonly IDbContextFactory<SuperAdminDbContext> _dbs;
    private readonly IOptionsMonitor<SuperAdminOptions> _options;
    private readonly TimeProvider _time;
    private readonly ILogger<OperationLogWriter> _log;

    public OperationLogWriter(
        OperationLogQueue queue,
        IServiceScopeFactory scopes,
        IDbContextFactory<SuperAdminDbContext> dbs,
        IOptionsMonitor<SuperAdminOptions> options,
        TimeProvider time,
        ILogger<OperationLogWriter> log)
    {
        _queue = queue;
        _scopes = scopes;
        _dbs = dbs;
        _options = options;
        _time = time;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var nextPurge = _time.GetUtcNow().AddMinutes(2);
        var batch = new List<SaOperationLog>(200);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                wait.CancelAfter(TimeSpan.FromSeconds(30));
                bool hasData;
                try
                {
                    hasData = await _queue.Reader.WaitToReadAsync(wait.Token);
                }
                catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
                {
                    hasData = false;
                }

                if (hasData)
                {
                    while (batch.Count < 200 && _queue.Reader.TryRead(out var entry))
                    {
                        batch.Add(entry);
                    }

                    await FlushAsync(batch, stoppingToken);
                }

                if (_time.GetUtcNow() >= nextPurge)
                {
                    nextPurge = _time.GetUtcNow().AddHours(24);
                    await PurgeAsync(stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "SuperAdmin: failed to write operation log entries.");
                batch.Clear();
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        // Drain what is left on shutdown.
        while (_queue.Reader.TryRead(out var entry))
        {
            batch.Add(entry);
        }

        if (batch.Count > 0)
        {
            try
            {
                await FlushAsync(batch, CancellationToken.None);
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "SuperAdmin: failed to write operation log entries on shutdown.");
            }
        }
    }

    private async Task FlushAsync(List<SaOperationLog> batch, CancellationToken ct)
    {
        if (batch.Count == 0)
        {
            return;
        }

        var entries = batch.ToArray();
        batch.Clear();
        await using var scope = _scopes.CreateAsyncScope();
        foreach (var sink in scope.ServiceProvider.GetServices<IOperationLogSink>())
        {
            try
            {
                await sink.WriteAsync(entries, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.LogError(ex, "SuperAdmin: operation log sink {Sink} failed to write {Count} entries.", sink.GetType().Name, entries.Length);
            }
        }
    }

    private async Task PurgeAsync(CancellationToken ct)
    {
        var o = _options.CurrentValue.OperationLog;
        var days = o.RetentionDays;
        if (days <= 0 || !o.WriteToDatabase)
        {
            return;
        }

        await using var db = await _dbs.CreateDbContextAsync(ct);
        var cutoff = _time.GetUtcNow().UtcDateTime.AddDays(-days);
        var deleted = await db.OperationLogs.Where(l => l.CreatedAt < cutoff).ExecuteDeleteAsync(ct);
        if (deleted > 0)
        {
            _log.LogInformation("SuperAdmin: purged {Count} operation log entries older than {Days} days.", deleted, days);
        }
    }
}
