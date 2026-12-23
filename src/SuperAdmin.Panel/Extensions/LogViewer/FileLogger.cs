using System.Globalization;
using System.Text;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace SuperAdmin.Panel.Extensions
{
    /// <summary>Options of the file logger of <c>builder.Logging.AddSuperAdminFile()</c>.</summary>
    public sealed class SuperAdminFileLoggerOptions
    {
        /// <summary>The folder of the files, relative to the content root. Default <c>logs</c>, where the <see cref="LogViewer"/> reads.</summary>
        public string Folder { get; set; } = "logs";

        /// <summary>The start of the file names: <c>app</c> writes <c>app-2026-12-23.log</c>, one file a day.</summary>
        public string FileName { get; set; } = "app";

        /// <summary>The lowest level that is written. Default <see cref="LogLevel.Information"/>. The <c>Logging</c> section filters too.</summary>
        public LogLevel MinimumLevel { get; set; } = LogLevel.Information;

        /// <summary>How many daily files are kept. Older ones are deleted. Default 14; 0 keeps them all.</summary>
        public int RetainedFiles { get; set; } = 14;
    }

    /// <summary>
    /// Writes log entries to a file a day, in the text form that the <see cref="LogViewer"/> reads best:
    /// <c>2026-12-23 10:15:00.123 +06:00 [ERR] Category: message</c>, with the exception on the lines below.
    /// </summary>
    [ProviderAlias("SuperAdminFile")]
    public sealed class SuperAdminFileLoggerProvider : ILoggerProvider
    {
        private readonly Channel<(DateTimeOffset Time, string Text)> _queue =
            Channel.CreateBounded<(DateTimeOffset, string)>(new BoundedChannelOptions(10_000) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });

        private readonly SuperAdminFileLoggerOptions _options;
        private readonly string _folder;
        private readonly Task _writer;
        private string? _lastFile;

        public SuperAdminFileLoggerProvider(IOptions<SuperAdminFileLoggerOptions> options, IHostEnvironment environment)
        {
            _options = options.Value;
            _folder = Path.GetFullPath(Path.Combine(environment.ContentRootPath, _options.Folder));
            _writer = Task.Run(WriteAsync);
        }

        /// <summary>The file that today's entries go to.</summary>
        public string CurrentFile(DateTimeOffset now) => Path.Combine(_folder, $"{_options.FileName}-{now:yyyy-MM-dd}.log");

        public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName);

        public void Dispose()
        {
            _queue.Writer.TryComplete();
            _writer.Wait(TimeSpan.FromSeconds(3));
        }

        internal bool IsEnabled(LogLevel level) => level != LogLevel.None && level >= _options.MinimumLevel;

        internal void Add(DateTimeOffset time, string text) => _queue.Writer.TryWrite((time, text));

        private async Task WriteAsync()
        {
            var batch = new StringBuilder();
            while (await _queue.Reader.WaitToReadAsync())
            {
                // One open of the file per batch, so the log viewer can delete or empty it between batches.
                string? file = null;
                batch.Clear();
                while (batch.Length < 1 << 20 && _queue.Reader.TryRead(out var item))
                {
                    var target = CurrentFile(item.Time);
                    if (file is not null && file != target)
                    {
                        Append(file, batch);
                        batch.Clear();
                    }

                    file = target;
                    batch.Append(item.Text);
                }

                if (file is not null)
                {
                    Append(file, batch);
                }
            }
        }

        private void Append(string file, StringBuilder text)
        {
            try
            {
                Directory.CreateDirectory(_folder);
                using (var stream = new FileStream(file, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                {
                    var bytes = Encoding.UTF8.GetBytes(text.ToString());
                    stream.Write(bytes, 0, bytes.Length);
                }

                if (file != _lastFile)
                {
                    _lastFile = file;
                    DeleteOld();
                }
            }
            catch (IOException)
            {
                // A log must never stop the application. The entries of this batch are lost.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        private void DeleteOld()
        {
            if (_options.RetainedFiles <= 0)
            {
                return;
            }

            var old = Directory.GetFiles(_folder, _options.FileName + "-????-??-??.log")
                .OrderByDescending(f => f, StringComparer.Ordinal)
                .Skip(_options.RetainedFiles);
            foreach (var file in old)
            {
                try
                {
                    File.Delete(file);
                }
                catch (IOException)
                {
                }
            }
        }

        private sealed class FileLogger(SuperAdminFileLoggerProvider provider, string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => provider.IsEnabled(logLevel);

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (!IsEnabled(logLevel))
                {
                    return;
                }

                var now = DateTimeOffset.Now;
                var text = new StringBuilder()
                    .Append(now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture))
                    .Append(" [").Append(Short(logLevel)).Append("] ")
                    .Append(category).Append(": ")
                    .Append(formatter(state, exception));
                if (exception is not null)
                {
                    text.AppendLine().Append(exception);
                }

                provider.Add(now, text.AppendLine().ToString());
            }

            private static string Short(LogLevel level) => level switch
            {
                LogLevel.Trace => "TRC",
                LogLevel.Debug => "DBG",
                LogLevel.Information => "INF",
                LogLevel.Warning => "WRN",
                LogLevel.Error => "ERR",
                _ => "CRT",
            };
        }
    }
}

namespace Microsoft.Extensions.Logging
{
    public static class SuperAdminFileLoggerExtensions
    {
        /// <summary>
        /// Writes the log to a file a day in <c>logs</c>, for the <see cref="SuperAdmin.Panel.Extensions.LogViewer"/>:
        /// <code>builder.Logging.AddSuperAdminFile();</code>
        /// </summary>
        public static ILoggingBuilder AddSuperAdminFile(this ILoggingBuilder logging, Action<SuperAdmin.Panel.Extensions.SuperAdminFileLoggerOptions>? configure = null)
        {
            ArgumentNullException.ThrowIfNull(logging);
            if (configure is not null)
            {
                logging.Services.Configure(configure);
            }

            logging.Services.TryAddEnumerable(ServiceDescriptor.Singleton<ILoggerProvider, SuperAdmin.Panel.Extensions.SuperAdminFileLoggerProvider>());
            return logging;
        }
    }
}
