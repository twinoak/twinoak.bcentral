using System.Globalization;
using System.Text;
using BCentral.Hub.Core.Log;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging.Console;
using Microsoft.Extensions.Options;

namespace BCentral.Hub.Http;

// The hub's console log (P5-38, open-questions 4.56): one line per record, and nothing that came
// from outside can start a line.
//
//   2026-12-20T10:15:02.417Z warn bcentral: GET /sync/x\n2026-…: database busy; answered 503 store_unavailable
//
// A record is time (UTC), level, category and the rendered message, on one line. An exception's
// type and message follow on that line after " | ", an inner exception's after " ---> "; the
// stack frames are continuation lines that begin with four spaces, so no line of a record can be
// read as the start of another: a record's first line begins with a digit of its time, every
// other line with white space.
//
// The message, the scope values (when Logging:Console:FormatterOptions:IncludeScopes is on), the
// category and every part of an exception go through LogText: a control character is written as
// a visible escape and a backslash as two. That is done here, for every record of every category
// — the hub's own and ASP.NET's — and at no call site: a log call passes its values as they are.
public sealed class OneLineConsoleFormatter : ConsoleFormatter
{
    public const string FormatterName = "bcentral";

    private const string Continuation = "    ";

    private readonly IOptionsMonitor<ConsoleFormatterOptions> options;
    private readonly TimeProvider clock;

    public OneLineConsoleFormatter(IOptionsMonitor<ConsoleFormatterOptions> options)
        : this(options, TimeProvider.System)
    {
    }

    // The log's times are the machine's, not the hub's journal clock: `clock` is for the tests.
    public OneLineConsoleFormatter(IOptionsMonitor<ConsoleFormatterOptions> options, TimeProvider clock)
        : base(FormatterName)
    {
        this.options = options;
        this.clock = clock;
    }

    public override void Write<TState>(in LogEntry<TState> logEntry, IExternalScopeProvider? scopeProvider, TextWriter textWriter)
    {
        var message = logEntry.Formatter?.Invoke(logEntry.State, logEntry.Exception);
        if (logEntry.Exception is null && message is null)
        {
            return;
        }
        var record = new StringBuilder(160);
        record.Append(clock.GetUtcNow().UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture));
        record.Append(' ').Append(Level(logEntry.LogLevel)).Append(' ');
        LogText.AppendEscaped(record, logEntry.Category);
        record.Append(':');
        if (options.CurrentValue.IncludeScopes && scopeProvider is not null)
        {
            scopeProvider.ForEachScope(
                (scope, line) =>
                {
                    line.Append(" => ");
                    LogText.AppendEscaped(line, scope?.ToString());
                },
                record);
        }
        record.Append(' ');
        LogText.AppendEscaped(record, message);
        if (logEntry.Exception is not null)
        {
            AppendException(record, logEntry.Exception);
        }
        else
        {
            record.Append(Environment.NewLine);
        }
        // One write per record, so two records are never interleaved by the writer.
        textWriter.Write(record.ToString());
    }

    // The exception and those inside it, outermost first: types and messages on the record's
    // line, then each one's frames as continuation lines (an inner exception's under a
    // "---> Type" line of their own).
    private static void AppendException(StringBuilder record, Exception exception)
    {
        var chain = new List<Exception>();
        Flatten(exception, chain);
        for (var i = 0; i < chain.Count; i++)
        {
            record.Append(i == 0 ? " | " : " ---> ");
            LogText.AppendEscaped(record, chain[i].GetType().FullName);
            record.Append(": ");
            LogText.AppendEscaped(record, chain[i].Message);
        }
        record.Append(Environment.NewLine);
        for (var i = 0; i < chain.Count; i++)
        {
            var trace = chain[i].StackTrace;
            if (string.IsNullOrEmpty(trace))
            {
                continue;
            }
            if (i > 0)
            {
                record.Append(Continuation).Append("---> ");
                LogText.AppendEscaped(record, chain[i].GetType().FullName);
                record.Append(Environment.NewLine);
            }
            foreach (var frame in trace.Split('\n'))
            {
                var trimmed = frame.Trim();
                if (trimmed.Length == 0)
                {
                    continue;
                }
                record.Append(Continuation);
                LogText.AppendEscaped(record, trimmed);
                record.Append(Environment.NewLine);
            }
        }
    }

    private static void Flatten(Exception exception, List<Exception> chain)
    {
        // A chain that is deeper than this is cut: the log says what failed, not all of it.
        if (chain.Count >= 16)
        {
            return;
        }
        chain.Add(exception);
        if (exception is AggregateException aggregate)
        {
            foreach (var inner in aggregate.InnerExceptions)
            {
                Flatten(inner, chain);
            }
            return;
        }
        if (exception.InnerException is not null)
        {
            Flatten(exception.InnerException, chain);
        }
    }

    // The default console's four-letter words.
    private static string Level(LogLevel level)
    {
        return level switch
        {
            LogLevel.Trace => "trce",
            LogLevel.Debug => "dbug",
            LogLevel.Information => "info",
            LogLevel.Warning => "warn",
            LogLevel.Error => "fail",
            LogLevel.Critical => "crit",
            _ => "none",
        };
    }
}
