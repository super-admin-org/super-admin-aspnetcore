using System.Text.RegularExpressions;
using SuperAdmin.Panel.Extensions;

namespace SuperAdmin.Panel.Internal;

/// <summary>Sums up the end of a log file: how many entries of each level, and the errors and warnings, equal ones together, each with a fix.</summary>
internal sealed partial class LogAnalyzer(IReadOnlyList<(Regex Pattern, LogFix Fix)> own)
{
    /// <summary>How much of the end of a file the summary reads.</summary>
    public const long Limit = 4L * 1024 * 1024;

    private const int IssueLimit = 8;
    private const int ActivityLimit = 6;

    public sealed class Group
    {
        public required LogEntry Latest { get; set; }

        public int Count { get; set; }

        public string? FirstTime { get; set; }

        /// <summary>The exception's type and message, from the lines below the entry.</summary>
        public string? ExceptionType { get; set; }

        public string? ExceptionMessage { get; set; }

        /// <summary>The file and line, or the method, of the application that the exception went through first.</summary>
        public string? Location { get; set; }

        /// <summary>The SQL of a command of EF Core that failed.</summary>
        public string? Sql { get; set; }

        public required LogFix Fix { get; init; }

        /// <summary>Whether a rule knew the problem, or the fix is general advice.</summary>
        public bool Known { get; init; }
    }

    public sealed class Summary
    {
        public int Total { get; set; }

        public Dictionary<string, int> Counts { get; } = new();

        public List<Group> Issues { get; set; } = new();

        public int IssueCount { get; set; }

        public int Alerts { get; set; }

        public List<Group> Activity { get; set; } = new();

        public int ActivityCount { get; set; }

        public bool Partly { get; set; }

        public long Scanned { get; set; }

        public long Size { get; set; }

        public string? First { get; set; }

        public string? Last { get; set; }
    }

    public Summary Summarize(string path)
    {
        var size = new FileInfo(path).Length;
        var (entries, partly) = LogReader.Tail(path, Limit);
        var summary = new Summary { Partly = partly, Size = size, Scanned = Math.Min(size, Limit) };
        var groups = new Dictionary<string, Group>();
        foreach (var entry in entries.Where(e => e.Level.Length > 0))
        {
            summary.Total++;
            summary.Counts[entry.Level] = summary.Counts.GetValueOrDefault(entry.Level) + 1;
            summary.First ??= entry.Time;
            summary.Last = entry.Time ?? summary.Last;
            var alert = entry.Level is "critical" or "error" or "warning";
            if (alert)
            {
                summary.Alerts++;
            }

            var (type, message) = Exception(entry);
            var key = entry.Level + "|" + Normalize(type + " " + (alert ? entry.Message + " " + message : entry.Message));
            if (groups.TryGetValue(key, out var group))
            {
                group.Count++;
                group.Latest = entry;
                continue;
            }

            if (groups.Count >= 4000)
            {
                continue;
            }

            var (fix, known) = alert ? FixFor(entry, type, message) : (new LogFix { Title = "" }, false);
            groups[key] = new Group
            {
                Latest = entry, Count = 1, FirstTime = entry.Time, ExceptionType = type, ExceptionMessage = message,
                Location = Location(entry.Details.ToString()), Sql = Sql(entry), Fix = fix, Known = known,
            };
        }

        var issues = groups.Values.Where(g => g.Latest.Level is "critical" or "error" or "warning")
            .OrderBy(g => g.Latest.Level == "warning" ? 1 : 0).ThenByDescending(g => g.Count).ThenByDescending(g => g.Latest.Offset).ToList();
        var activity = groups.Values.Where(g => g.Latest.Level is "information" or "debug" or "trace").OrderByDescending(g => g.Count).ToList();
        summary.IssueCount = issues.Count;
        summary.Issues = issues.Take(IssueLimit).ToList();
        summary.ActivityCount = activity.Count;
        summary.Activity = activity.Take(ActivityLimit).ToList();
        return summary;
    }

    private (LogFix Fix, bool Known) FixFor(LogEntry entry, string? type, string? message)
    {
        var text = string.Join("\n", entry.Category, entry.Message, type, message, entry.Details.Length > 2000 ? entry.Details.ToString(0, 2000) : entry.Details.ToString());
        foreach (var (pattern, fix) in own.Concat(BuiltIn))
        {
            if (pattern.IsMatch(text))
            {
                return (fix, true);
            }
        }

        return entry.Level == "warning" ? (UnknownWarning, false) : (UnknownError, false);
    }

    /// <summary>The exception's type and message, from the first line below the entry that names one.</summary>
    private static (string? Type, string? Message) Exception(LogEntry entry)
    {
        foreach (var line in entry.Details.ToString().Split('\n').Take(20))
        {
            var match = ExceptionLine().Match(line.Trim());
            if (match.Success)
            {
                return (match.Groups["type"].Value, match.Groups["message"].Success ? match.Groups["message"].Value.Trim() : null);
            }
        }

        return (null, null);
    }

    private static readonly string[] Framework =
    {
        "System.", "Microsoft.", "Npgsql", "MySql", "MySqlConnector", "Pomelo.", "Oracle.", "Swashbuckle.", "lambda_method", "Serilog.", "NLog.",
        "SuperAdmin.Rbac.", "SuperAdmin.Panel.", "Polly.", "Castle.", "Hangfire.", "Quartz.",
    };

    /// <summary>The first frame of the stack trace that is the application's, not of .NET or a library.</summary>
    private static string? Location(string details)
    {
        foreach (var line in details.Split('\n'))
        {
            var match = FrameLine().Match(line.Trim());
            if (!match.Success)
            {
                continue;
            }

            var method = match.Groups["method"].Value;
            if (!Framework.Any(f => method.StartsWith(f, StringComparison.Ordinal)))
            {
                return match.Groups["file"].Success
                    ? Path.GetFileName(match.Groups["file"].Value) + ":" + match.Groups["line"].Value + " (" + Short(method) + ")"
                    : Short(method);
            }
        }

        return null;
    }

    private static string Short(string method)
    {
        var paren = method.IndexOf('(');
        var name = paren > 0 ? method[..paren] : method;
        var parts = name.Split('.');
        return parts.Length > 2 ? string.Join('.', parts[^2..]) : name;
    }

    private static string? Sql(LogEntry entry)
    {
        if (!entry.Message.Contains("DbCommand", StringComparison.Ordinal) && entry.Category?.Contains("Database.Command", StringComparison.Ordinal) != true)
        {
            return null;
        }

        var lines = entry.Details.ToString().Split('\n');
        var sql = lines.TakeWhile(l => !ExceptionLine().IsMatch(l.Trim()) && !l.TrimStart().StartsWith("at ", StringComparison.Ordinal)).ToList();
        var text = string.Join('\n', sql).Trim();
        return text.Length == 0 ? null : text.Length > 2000 ? text[..2000] + " …" : text;
    }

    /// <summary>The words that tell messages apart, without numbers, ids and quoted values, which differ from entry to entry.</summary>
    private static string Normalize(string text)
    {
        var t = text.Length > 400 ? text[..400] : text;
        t = Guid().Replace(t, "#");
        t = Quoted().Replace(t, "'…'");
        t = Number().Replace(t, "#");
        return t.Trim();
    }

    [GeneratedRegex(@"^(?<type>[A-Za-z_][\w`]*(?:\.[A-Za-z_][\w`]*)*(?:Exception|Error))(?::\s*(?<message>.*))?$")]
    private static partial Regex ExceptionLine();

    [GeneratedRegex(@"^at (?<method>[^\s(]+\([^)]*\))(?: in (?<file>.+):line (?<line>\d+))?")]
    private static partial Regex FrameLine();

    [GeneratedRegex(@"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}")]
    private static partial Regex Guid();

    [GeneratedRegex("'[^']{0,200}'|\"[^\"]{0,200}\"")]
    private static partial Regex Quoted();

    [GeneratedRegex(@"\d+")]
    private static partial Regex Number();

    private static readonly LogFix UnknownError = new()
    {
        Title = "An error",
        Cause = "The rules don't know this error. The message and the first line of the application in the trace tell where it happened.",
        Steps =
        {
            "Open Full trace and find the first line that names your code, with its file and line.",
            "Search the exception's type and message on the web, or in the issues of the library that threw it.",
            "If it happens again and again, add a rule of your own with LogViewer.Suggest(...).",
        },
    };

    private static readonly LogFix UnknownWarning = new()
    {
        Title = "A warning",
        Cause = "A warning is a problem that the application survived. It may become an error, or it may be expected.",
        Steps =
        {
            "Read the message and the name of the logger that wrote it.",
            "If it is expected, raise the minimum level of that logger in the Logging section of appsettings.json.",
        },
    };

    private static Regex R(string pattern) => new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    /// <summary>The fixes that the log viewer knows, the first match wins: specific ones before general ones.</summary>
    private static readonly IReadOnlyList<(Regex Pattern, LogFix Fix)> BuiltIn = new List<(Regex, LogFix)>
    {
        (R(@"no such table|relation "".+"" does not exist|Invalid object name|Table '.+' doesn't exist|ORA-00942"), new LogFix
        {
            Title = "A table is missing",
            Cause = "The database lacks a table of the model. A migration didn't run on this database, or the application points to another database.",
            Steps = { "Check the connection string: it may name another database.", "Apply the migrations to this database." },
            Commands = { "dotnet ef database update" },
        }),
        (R(@"no such column|column "".+"" (of relation "".+"" )?does not exist|Invalid column name|Unknown column|ORA-00904"), new LogFix
        {
            Title = "A column is missing",
            Cause = "The model has a property that the table lacks: the database is older than the code.",
            Steps = { "Add a migration for the change of the model, if there is none.", "Apply the migrations to this database." },
            Commands = { "dotnet ef migrations add AddMissingColumn", "dotnet ef database update" },
        }),
        (R(@"Login failed for user|password authentication failed|Access denied for user|ORA-01017|authentication failed"), new LogFix
        {
            Title = "The database refused the login",
            Cause = "The user name or the password of the connection string is wrong, or the user may not connect from this server.",
            Steps = { "Check the user and the password of the connection string, in appsettings.json, the environment or the secrets.", "Check that the user may connect from this host." },
        }),
        (R(@"Cannot open database "".+"" requested by the login|database "".+"" does not exist|Unknown database|ORA-12514"), new LogFix
        {
            Title = "The database doesn't exist",
            Cause = "The connection string names a database that the server doesn't have.",
            Steps = { "Check the name of the database in the connection string.", "Create the database, then apply the migrations." },
            Commands = { "dotnet ef database update" },
        }),
        (R(@"connection pool|Too many connections|too many clients|remaining connection slots"), new LogFix
        {
            Title = "The database has no free connection",
            Cause = "Every connection is in use: queries take long, or code keeps connections open, such as a DbContext that is never disposed.",
            Steps = { "Look for slow queries at the time of the errors.", "Create DbContexts per request or with IDbContextFactory, and dispose them.", "Raise Max Pool Size in the connection string only after that." },
        }),
        (R(@"database is locked|SQLITE_BUSY|SQLite Error 5"), new LogFix
        {
            Title = "SQLite is busy",
            Cause = "Another connection writes to the SQLite file, and SQLite allows one writer at a time.",
            Steps = { "Keep write transactions short.", "Add Default Timeout=30 to the connection string, or move to a server database for many writers." },
        }),
        (R(@"unable to open database file|SQLite Error 14"), new LogFix
        {
            Title = "The SQLite file can't be opened",
            Cause = "The folder of the SQLite file doesn't exist, or the application may not write in it.",
            Steps = { "Check the path of Data Source in the connection string; a relative path starts in the working folder.", "Let the user of the application write in that folder." },
        }),
        (R(@"Execution Timeout Expired|timeout period elapsed|statement timeout|Lock wait timeout|deadlock"), new LogFix
        {
            Title = "A query took too long",
            Cause = "A query ran longer than the command timeout, or waited for a lock that another transaction held.",
            Steps = { "Find the query in the trace or the SQL, and run it with an execution plan.", "Add the index that it needs, or load fewer rows.", "Keep transactions short so they hold locks briefly." },
        }),
        (R(@"A network-related or instance-specific error|could not connect to server|Unable to connect to any of the specified MySQL hosts|Failed to connect to [\d.:]+|Connection refused.*(5432|3306|1433|1521)|ORA-12541"), new LogFix
        {
            Title = "The database server can't be reached",
            Cause = "The server of the database is down, or the host or the port of the connection string is wrong, or a firewall is in between.",
            Steps = { "Check that the database server runs.", "Check the host and the port of the connection string.", "Check the firewall between the application and the database." },
        }),
        (R(@"UNIQUE constraint failed|duplicate key|Duplicate entry|violates unique constraint|ORA-00001|Cannot insert duplicate key"), new LogFix
        {
            Title = "The value exists already",
            Cause = "A row was saved with a value that another row has, in a column with a unique index.",
            Steps = { "Check the value before saving, such as with Unique() on the input of a form.", "Catch DbUpdateException where two requests may save the same value at once." },
        }),
        (R(@"FOREIGN KEY constraint failed|violates foreign key constraint|conflicted with the (FOREIGN KEY|REFERENCE) constraint|a foreign key constraint fails|ORA-0229[12]"), new LogFix
        {
            Title = "The related row is missing or still in use",
            Cause = "A row points to a row that doesn't exist, or a row was deleted while other rows still point to it.",
            Steps = { "Check the id of the related row before saving.", "Delete the rows that point to a row first, or set the relationship to cascade or set null." },
        }),
        (R(@"NOT NULL constraint failed|null value in column|Cannot insert the value NULL|cannot be null|ORA-01400"), new LogFix
        {
            Title = "A required column got no value",
            Cause = "A row was saved without a value for a column that can't be empty.",
            Steps = { "Give the property a value, or a default in the model.", "Make the column nullable with a migration, if it may be empty." },
        }),
        (R(@"DbUpdateConcurrencyException|expected to affect 1 row\(s\), but actually affected 0"), new LogFix
        {
            Title = "Someone else changed the row",
            Cause = "The row changed or was deleted after it was read, and its concurrency token no longer matched.",
            Steps = { "Load the row again and repeat the change, or show the admin that the row changed.", "It is expected now and then when two people edit the same row." },
        }),
        (R(@"A second operation was started on this context|DbContext.*not thread-safe"), new LogFix
        {
            Title = "A DbContext is used by two tasks at once",
            Cause = "Two queries ran on one DbContext at the same time, such as without await, or from a singleton.",
            Steps = { "Await each query before the next.", "Use IDbContextFactory to create a DbContext per task in background work." },
        }),
        (R(@"Cannot access a disposed context|ObjectDisposedException.*(DbContext|Context)"), new LogFix
        {
            Title = "A DbContext was used after it ended",
            Cause = "Code kept a DbContext of a request, and used it after the request ended, such as in a background task.",
            Steps = { "Create a scope or use IDbContextFactory in background work.", "Don't keep a DbContext in a singleton or a static field." },
        }),
        (R(@"PendingModelChangesWarning|pending changes"), new LogFix
        {
            Title = "The model has changes without a migration",
            Cause = "The entities changed since the last migration, so the database can't follow them.",
            Steps = { "Add a migration and apply it." },
            Commands = { "dotnet ef migrations add ModelChanges", "dotnet ef database update" },
        }),
        (R(@"ConnectionString property has not been initialized|No database provider has been configured|connection string .* (not found|is missing)"), new LogFix
        {
            Title = "No database is configured",
            Cause = "The application found no connection string, so the DbContext doesn't know its database.",
            Steps = { "Add the connection string under ConnectionStrings in appsettings.json, the environment or the secrets.", "Check that its name matches GetConnectionString(\"...\")." },
        }),
        (R(@"SuperAdmin.*(table|column).*(missing|does not exist)|sa_[a-z_]+.*(doesn't exist|does not exist|no such table)"), new LogFix
        {
            Title = "The tables of Super Admin are missing or old",
            Cause = "The database lacks a table or a column of SuperAdmin.Rbac, such as after an upgrade with Database:Mode None.",
            Steps = { "With Database:Mode Migrate, start the application once.", "With scripts, write the script and run it on the database." },
            Commands = { "dotnet run -- superadmin sql-script --output superadmin.sql" },
        }),
        (R(@"Unable to resolve service for type"), new LogFix
        {
            Title = "A service isn't registered",
            Cause = "A class asks for a service in its constructor that Program.cs didn't add.",
            Steps = { "Add the service in Program.cs, such as builder.Services.AddScoped<IMyService, MyService>().", "Check the type: an interface and its class are different services." },
        }),
        (R(@"Cannot consume scoped service .* from singleton|Cannot resolve scoped service .* from root provider"), new LogFix
        {
            Title = "A singleton uses a scoped service",
            Cause = "A service that lives as long as the application asks for one that lives for a request, such as a DbContext.",
            Steps = { "Make the outer service scoped too, or create a scope with IServiceScopeFactory when it needs the inner one.", "Use IDbContextFactory for a DbContext." },
        }),
        (R(@"AntiforgeryValidationException|antiforgery token could not be decrypted|required antiforgery"), new LogFix
        {
            Title = "A form came with an old or missing token",
            Cause = "The form was opened before a restart or on another server, and the keys of Data Protection changed. Or the form lacks the token.",
            Steps = { "Keep the keys of Data Protection in a folder or a database that every server and every restart shares.", "Admins can load the page again and send the form again." },
            Commands = { "builder.Services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(\"keys\"));" },
        }),
        (R(@"key \{[0-9a-f-]+\} was not found in the key ring|Error unprotecting the session cookie|The payload was invalid"), new LogFix
        {
            Title = "Protected data can't be read",
            Cause = "Cookies or tokens were protected with keys that this server doesn't have: keys aren't shared or were lost in a restart.",
            Steps = { "Keep the keys of Data Protection in a place that every server and every restart shares.", "Admins sign in again once." },
            Commands = { "builder.Services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(\"keys\"));" },
        }),
        (R(@"NullReferenceException|Object reference not set to an instance of an object"), new LogFix
        {
            Title = "A value was null",
            Cause = "Code used a value that was null, such as a row that wasn't found or a relationship that wasn't loaded.",
            Steps = { "Open Full trace: the first line of your code is where it happened.", "Check the value for null there, or load the relationship with Include(...)." },
        }),
        (R(@"InvalidCastException|Unable to cast object of type"), new LogFix
        {
            Title = "A value has another type",
            Cause = "Code treated a value as a type that it isn't, such as a column of another type than the property.",
            Steps = { "Compare the type of the property with the type of the column.", "Use the right type, or convert the value." },
        }),
        (R(@"FormatException|was not in a correct format|was not recognized as a valid (DateTime|Boolean)"), new LogFix
        {
            Title = "Text couldn't be read as a number or a date",
            Cause = "Text from a request, a file or the configuration doesn't have the form that the code expects.",
            Steps = { "Use TryParse and tell the user what is wrong.", "Parse with CultureInfo.InvariantCulture where the text isn't typed by a person." },
        }),
        (R(@"FileNotFoundException|Could not find file|DirectoryNotFoundException|Could not find a part of the path"), new LogFix
        {
            Title = "A file or a folder is missing",
            Cause = "The application looked for a file that isn't there. A relative path starts in the working folder, which a service may set elsewhere.",
            Steps = { "Build the path from IWebHostEnvironment.ContentRootPath.", "Check that the publish includes the file." },
        }),
        (R(@"UnauthorizedAccessException|Access to the path .* is denied|Permission denied"), new LogFix
        {
            Title = "The application may not read or write a file",
            Cause = "The user that runs the application lacks the right to a file or a folder.",
            Steps = { "Give that user the right to the folder, such as uploads or logs.", "On IIS the user is the identity of the application pool." },
        }),
        (R(@"being used by another process|There is not enough space|No space left on device|disk full"), new LogFix
        {
            Title = "A file is in use, or the disk is full",
            Cause = "Another process holds the file, or the disk has no free space.",
            Steps = { "Free space on the disk, such as old logs and backups.", "Open files with FileShare where two processes read them." },
        }),
        (R(@"OutOfMemoryException|Insufficient memory"), new LogFix
        {
            Title = "The application ran out of memory",
            Cause = "Code loaded too much at once, such as a whole table or a large file.",
            Steps = { "Load rows in pages, and stream files instead of reading them into memory.", "Give the server more memory only after that." },
        }),
        (R(@"Address already in use|Failed to bind to address"), new LogFix
        {
            Title = "The port is taken",
            Cause = "Another process, or another copy of the application, listens on the port.",
            Steps = { "Stop the other process, or choose another port with --urls or ASPNETCORE_URLS." },
        }),
        (R(@"Failed to determine the https port for redirect"), new LogFix
        {
            Title = "HTTPS redirection has no port",
            Cause = "app.UseHttpsRedirection() runs, but the application listens on http only.",
            Steps = { "Listen on https too, or set HttpsRedirection:HttpsPort.", "Behind a proxy that ends https, remove UseHttpsRedirection or forward the headers." },
        }),
        (R(@"The (partial )?view '.+' was not found|The layout view '.+' could not be located"), new LogFix
        {
            Title = "A view is missing",
            Cause = "A page or a controller asked for a Razor view that isn't in the folders it searches.",
            Steps = { "Check the name and the folder of the view.", "Check that the publish includes the view, or that the Razor class library is referenced." },
        }),
        (R(@"Request body too large|Multipart body length limit"), new LogFix
        {
            Title = "An upload is too large",
            Cause = "A request was larger than the limit of the server.",
            Steps = { "Raise the limit with [RequestSizeLimit] or Kestrel's MaxRequestBodySize, and FormOptions.MultipartBodyLengthLimit.", "On IIS raise maxAllowedContentLength too." },
        }),
        (R(@"Unhandled exception rendering component|circuit"), new LogFix
        {
            Title = "A Blazor component failed",
            Cause = "A component threw while it rendered or handled an event, and the circuit of that browser ended.",
            Steps = { "Open Full trace: the first line of your code is the component.", "Add an ErrorBoundary around parts that may fail." },
        }),
        (R(@"SmtpException|SmtpCommandException|Mailbox unavailable"), new LogFix
        {
            Title = "An email couldn't be sent",
            Cause = "The mail server refused the login, the sender, or the recipient, or it can't be reached.",
            Steps = { "Check the host, the port, the user and the password of the mail settings.", "Check that the sender may send through that server." },
        }),
        (R(@"JsonException|The JSON value could not be converted|is an invalid start of a value"), new LogFix
        {
            Title = "JSON couldn't be read",
            Cause = "Text that should be JSON isn't, or its values don't fit the class, such as text where a number belongs.",
            Steps = { "Log the text that was read, and compare it with the class.", "Check the content type of the answer of the other service." },
        }),
        (R(@"HttpRequestException|No such host is known|Name or service not known|The SSL connection could not be established|remote certificate is invalid"), new LogFix
        {
            Title = "A call to another service failed",
            Cause = "A service that the application calls can't be reached, has no valid certificate, or answered with an error.",
            Steps = { "Check the address of the service and whether it runs.", "Give HttpClient a timeout and retry with backoff where calls may fail." },
        }),
        (R(@"TaskCanceledException|OperationCanceledException|A task was canceled|The operation was canceled"), new LogFix
        {
            Title = "Work was cancelled",
            Cause = "A browser closed a request, a timeout ended a call, or the application stopped. It is often harmless.",
            Steps = { "Ignore it when the browser closed the request.", "Raise the timeout of HttpClient if calls to another service are cut." },
        }),
        (R(@"KeyNotFoundException|The given key .* was not present"), new LogFix
        {
            Title = "A key is missing",
            Cause = "Code read a dictionary or a setting with a key that isn't there.",
            Steps = { "Use TryGetValue, or check the configuration for the key." },
        }),
        (R(@"System\.TimeoutException"), new LogFix
        {
            Title = "Something took too long",
            Cause = "The code waited for another service, a lock or a network answer, and gave up.",
            Steps =
            {
                "The line of your code above shows what it waited for. Check that this service is up and can be reached from the server.",
                "When the service is slow by nature, raise the timeout of its client, or do the work in the background.",
            },
        }),
        (R(@"Failed executing DbCommand"), new LogFix
        {
            Title = "A query failed",
            Cause = "EF Core logs the SQL of a query that failed. The reason is in the exception that is logged right after it.",
            Steps =
            {
                "Look for the exception with the same time: it says what the database didn't accept.",
                "Run the SQL in a database tool, or in the database terminal of the helpers, to see the error by itself.",
            },
        }),
        (R(@"InvalidOperationException"), new LogFix
        {
            Title = "An operation isn't possible in this state",
            Cause = "Code called something at a moment it isn't allowed, such as Single() on a query with no row.",
            Steps = { "Read the message: it usually names what is wrong.", "Open Full trace for the line of your code." },
        }),
    };
}
