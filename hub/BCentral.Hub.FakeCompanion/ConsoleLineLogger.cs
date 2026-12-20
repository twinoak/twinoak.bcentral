using BCentral.Hub.Core.Log;
using Microsoft.Extensions.Logging;

namespace BCentral.Hub.FakeCompanion;

// One line per event on stdout; the console app has no logging provider package. What a line
// says may have come over the control port or the radio link, so it goes through the hub's
// LogText (P5-38): a control character in it is written as an escape and cannot start a line.
public sealed class ConsoleLineLogger : ILogger
{
    private readonly TextWriter output;

    public ConsoleLineLogger()
        : this(Console.Out)
    {
    }

    public ConsoleLineLogger(TextWriter output)
    {
        this.output = output;
    }

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull
    {
        return null;
    }

    public bool IsEnabled(LogLevel logLevel)
    {
        return logLevel >= LogLevel.Information;
    }

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        output.WriteLine($"{DateTimeOffset.UtcNow:HH:mm:ss.fff} {LogText.Escape(formatter(state, exception))}");
    }
}
