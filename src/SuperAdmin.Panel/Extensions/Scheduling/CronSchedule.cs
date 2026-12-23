using System.Globalization;

namespace SuperAdmin.Panel.Extensions;

/// <summary>
/// A cron expression with five fields: minute, hour, day of the month, month, day of the week. Each field takes <c>*</c>,
/// numbers, lists (<c>1,15</c>), ranges (<c>1-5</c>), steps (<c>*/10</c>) and, for months and weekdays, English names.
/// <c>@hourly</c>, <c>@daily</c>, <c>@weekly</c>, <c>@monthly</c> and <c>@yearly</c> work too.
/// </summary>
internal sealed class CronSchedule
{
    private static readonly string[] MonthNames = { "jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec" };
    private static readonly string[] DayNames = { "sun", "mon", "tue", "wed", "thu", "fri", "sat" };

    private static readonly Dictionary<string, string> Macros = new(StringComparer.OrdinalIgnoreCase)
    {
        ["@yearly"] = "0 0 1 1 *",
        ["@annually"] = "0 0 1 1 *",
        ["@monthly"] = "0 0 1 * *",
        ["@weekly"] = "0 0 * * 0",
        ["@daily"] = "0 0 * * *",
        ["@midnight"] = "0 0 * * *",
        ["@hourly"] = "0 * * * *",
    };

    private readonly bool[] _minutes;
    private readonly bool[] _hours;
    private readonly bool[] _days;
    private readonly bool[] _months;
    private readonly bool[] _weekdays;
    private readonly bool _anyDay;
    private readonly bool _anyWeekday;
    private readonly string[] _fields;

    private CronSchedule(string expression, string[] fields)
    {
        Expression = expression;
        _fields = fields;
        _minutes = Parse(fields[0], 0, 59, null, "minute");
        _hours = Parse(fields[1], 0, 23, null, "hour");
        _days = Parse(fields[2], 1, 31, null, "day of the month");
        _months = Parse(fields[3], 1, 12, MonthNames, "month");
        _weekdays = Parse(fields[4], 0, 7, DayNames, "day of the week");
        _weekdays[0] |= _weekdays[7];
        _anyDay = fields[2].StartsWith('*');
        _anyWeekday = fields[4].StartsWith('*');
    }

    /// <summary>The expression as it was written.</summary>
    public string Expression { get; }

    /// <summary>Reads an expression.</summary>
    /// <exception cref="ArgumentException">The expression isn't a schedule; the message says why.</exception>
    public static CronSchedule Parse(string expression)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expression);
        var text = expression.Trim();
        if (text.StartsWith('@') && !Macros.TryGetValue(text, out text!))
        {
            throw new ArgumentException($"The schedule \"{expression}\" isn't known. Use @hourly, @daily, @weekly, @monthly, @yearly or five fields.", nameof(expression));
        }

        var fields = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length != 5)
        {
            throw new ArgumentException($"The schedule \"{expression}\" needs five fields: minute, hour, day of the month, month and day of the week, such as \"0 3 * * *\".", nameof(expression));
        }

        try
        {
            return new CronSchedule(expression.Trim(), fields);
        }
        catch (FormatException error)
        {
            throw new ArgumentException($"The schedule \"{expression}\" is wrong: {error.Message}", nameof(expression));
        }
    }

    /// <summary>The first run after a time, in the zone's wall clock, or null when there is none within five years.</summary>
    public DateTimeOffset? Next(DateTimeOffset after, TimeZoneInfo zone)
    {
        var start = TimeZoneInfo.ConvertTime(after, zone).DateTime;
        var local = new DateTime(start.Year, start.Month, start.Day, start.Hour, start.Minute, 0).AddMinutes(1);
        var end = local.AddYears(5);
        while (local < end)
        {
            if (!_months[local.Month])
            {
                local = new DateTime(local.Year, local.Month, 1).AddMonths(1);
            }
            else if (!IsDay(local))
            {
                local = local.Date.AddDays(1);
            }
            else if (!_hours[local.Hour])
            {
                local = local.Date.AddHours(local.Hour + 1);
            }
            else if (!_minutes[local.Minute] || zone.IsInvalidTime(local))
            {
                local = local.AddMinutes(1);
            }
            else
            {
                // When the clock goes back, an hour comes twice: a run belongs to its first pass.
                var offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
                var run = new DateTimeOffset(local, offset);
                if (run > after)
                {
                    return run;
                }

                local = local.AddMinutes(1);
            }
        }

        return null;
    }

    /// <summary>Whether a run starts in this minute.</summary>
    public bool Matches(DateTimeOffset minute, TimeZoneInfo zone) => Next(minute.AddTicks(-1), zone) == minute;

    /// <summary>As cron does: when both fields are limited, either of them is enough.</summary>
    private bool IsDay(DateTime local)
    {
        var day = _days[local.Day];
        var weekday = _weekdays[(int)local.DayOfWeek];
        return _anyDay || _anyWeekday ? day && weekday : day || weekday;
    }

    private static bool[] Parse(string field, int min, int max, string[]? names, string what)
    {
        var allowed = new bool[max + 1];
        foreach (var part in field.Split(','))
        {
            var pieces = part.Split('/');
            var step = 1;
            if (pieces.Length > 2 || (pieces.Length == 2 && (!int.TryParse(pieces[1], NumberStyles.None, CultureInfo.InvariantCulture, out step) || step < 1 || step > max)))
            {
                throw new FormatException($"\"{part}\" isn't a step of the {what}.");
            }

            int from, to;
            if (pieces[0] == "*")
            {
                (from, to) = (min, max);
            }
            else
            {
                var range = pieces[0].Split('-');
                if (range.Length > 2)
                {
                    throw new FormatException($"\"{part}\" isn't a range of the {what}.");
                }

                from = Number(range[0], min, max, names, what);
                to = range.Length == 2 ? Number(range[1], min, max, names, what) : pieces.Length == 2 ? max : from;
                if (to < from)
                {
                    throw new FormatException($"the range \"{pieces[0]}\" of the {what} ends before it starts.");
                }
            }

            for (var i = from; i <= to; i += step)
            {
                allowed[i] = true;
            }
        }

        return allowed;
    }

    private static int Number(string text, int min, int max, string[]? names, string what)
    {
        if (names is not null && Array.FindIndex(names, n => n.Equals(text, StringComparison.OrdinalIgnoreCase)) is var i and >= 0)
        {
            return i + min;
        }

        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number < min || number > max)
        {
            throw new FormatException($"\"{text}\" isn't a {what} from {min} to {max}.");
        }

        return number;
    }

    /// <summary>The common schedules in words, such as "Every day at 03:00", or "" for the others.</summary>
    public string Words()
    {
        var days = DescribeDays();
        if (DescribeTime() is not var (when, isTime) || days is null)
        {
            return "";
        }

        if (isTime)
        {
            return days.Length == 0 ? "Every day at " + when : char.ToUpperInvariant(days[0]) + days[1..] + " at " + when;
        }

        return days.Length == 0 ? when : when + ", " + days;
    }

    private (string Text, bool IsTime)? DescribeTime()
    {
        var (minutes, hours) = (_fields[0], _fields[1]);
        if (hours == "*")
        {
            if (minutes == "*")
            {
                return ("Every minute", false);
            }

            if (Step(minutes) is { } every)
            {
                return (Every(every, "minute"), false);
            }
        }

        if (List(minutes, null, 0) is not [var minute])
        {
            return null;
        }

        if (hours == "*" || Step(hours) is not null)
        {
            var text = Every(Step(hours) ?? 1, "hour");
            return (minute > 0 ? $"{text} at minute {minute}" : text, false);
        }

        return List(hours, null, 0) is { } list ? (Join(list.Select(h => $"{h:00}:{minute:00}")), true) : null;
    }

    /// <summary>"" for every day, and null when words would be longer than the expression.</summary>
    private string? DescribeDays()
    {
        var (days, months, week) = (_fields[2], _fields[3], _fields[4]);
        if (days == "*" && months == "*")
        {
            if (week == "*")
            {
                return "";
            }

            if (week.ToLowerInvariant() is "1-5" or "mon-fri")
            {
                return "on weekdays";
            }

            return List(week, DayNames, 0) is { } weekdays
                ? Join(weekdays.Select(d => "every " + CultureInfo.InvariantCulture.DateTimeFormat.DayNames[d % 7]))
                : null;
        }

        if (week != "*" || List(days, null, 0) is not { } list)
        {
            return null;
        }

        var on = "on day " + Join(list.Select(d => d.ToString(CultureInfo.InvariantCulture)));
        if (months == "*")
        {
            return on + " of every month";
        }

        return List(months, MonthNames, 1) is { } names
            ? on + " of " + Join(names.Select(m => CultureInfo.InvariantCulture.DateTimeFormat.MonthNames[m - 1]))
            : null;
    }

    private static int? Step(string field) =>
        field.StartsWith("*/", StringComparison.Ordinal) && int.TryParse(field.AsSpan(2), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;

    /// <summary>The numbers of a plain list such as <c>1,15</c>, or null.</summary>
    private static List<int>? List(string field, string[]? names, int first)
    {
        var list = new List<int>();
        foreach (var text in field.Split(','))
        {
            var i = names is null ? -1 : Array.FindIndex(names, n => n.Equals(text, StringComparison.OrdinalIgnoreCase));
            if (i >= 0)
            {
                list.Add(i + first);
            }
            else if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var n))
            {
                list.Add(n);
            }
            else
            {
                return null;
            }
        }

        return list;
    }

    private static string Every(int n, string unit) => n == 1 ? "Every " + unit : $"Every {n} {unit}s";

    private static string Join(IEnumerable<string> words)
    {
        var list = words.ToList();
        return list.Count < 2 ? string.Concat(list) : string.Join(", ", list.Take(list.Count - 1)) + " and " + list[^1];
    }
}
