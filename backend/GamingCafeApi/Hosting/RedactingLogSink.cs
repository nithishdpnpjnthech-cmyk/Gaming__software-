using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Serilog.Core;
using Serilog.Events;
using Serilog.Parsing;

namespace GamingCafe.Diagnostics;

internal sealed class RedactingLogSink(Logger destination) : ILogEventSink, IDisposable
{
    private const string Redacted = "[REDACTED]";
    private static readonly Regex SensitiveName = new(
        "password|passwd|pwd|token|secret|credential|authorization|cookie|privatekey|signingkey|apikey|connectionstring|challenge|signature|querystring",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex SensitiveText = new(
        """[\w.+-]+://[^\s"'<>/?#]*@|\?[^\s"'<>]*|-----BEGIN [^-\r\n]*PRIVATE KEY-----[\s\S]*?(?:-----END [^-\r\n]*PRIVATE KEY-----|\z)|\bBearer\s+[^\s"',;]+|\beyJ[\w-]+\.[\w-]+\.[\w-]+|\b[\w.-]*(?:password|passwd|pwd|token|secret|credential|authorization|cookie|private[_ -]?key|signing[_ -]?key|api[_ -]?key|connection[_ -]?string|challenge|signature)[\w.-]*["']?\s*[:=]\s*[^\r\n]*""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(100));
    private static readonly MessageTemplateParser Parser = new();

    public void Emit(LogEvent logEvent)
    {
        if (!destination.IsEnabled(logEvent.Level))
            return;

        var template = SanitizeText(logEvent.MessageTemplate.Text);
        var parsedTemplate = template == logEvent.MessageTemplate.Text ? logEvent.MessageTemplate : Parser.Parse(template);
        var removedNames = new HashSet<string>(logEvent.MessageTemplate.Tokens.OfType<PropertyToken>()
            .Select(token => token.PropertyName), StringComparer.Ordinal);
        removedNames.ExceptWith(parsedTemplate.Tokens.OfType<PropertyToken>().Select(token => token.PropertyName));
        var properties = logEvent.Properties.Where(property => !removedNames.Contains(property.Key))
            .Select(property => new LogEventProperty(property.Key, Sanitize(property.Key, property.Value))).ToList();
        if (logEvent.Exception is { } exception)
        {
            properties.RemoveAll(property => property.Name == "ExceptionType");
            properties.Add(new LogEventProperty("ExceptionType", new ScalarValue(exception.GetType().FullName)));
            parsedTemplate = Parser.Parse(template + " (exception: {ExceptionType})");
        }

        destination.Write(new LogEvent(logEvent.Timestamp, logEvent.Level, null, parsedTemplate, properties));
    }

    internal static string SanitizeText(string value)
    {
        try { return SensitiveText.Replace(value, Redacted); }
        catch (RegexMatchTimeoutException) { return Redacted; }
    }

    private static LogEventPropertyValue Sanitize(string? name, LogEventPropertyValue value)
    {
        if (name != null && SensitiveName.IsMatch(string.Concat(name.Where(char.IsLetterOrDigit))))
            return new ScalarValue(Redacted);

        return value switch
        {
            ScalarValue { Value: string text } => new ScalarValue(SanitizeText(text)),
            ScalarValue { Value: Uri uri } => new ScalarValue(SanitizeText(uri.OriginalString)),
            ScalarValue { Value: null or ValueType } => value,
            ScalarValue => new ScalarValue(Redacted),
            SequenceValue sequence => new SequenceValue(sequence.Elements.Select(item => Sanitize(null, item))),
            StructureValue structure => new StructureValue(structure.Properties
                .Select(item => new LogEventProperty(item.Name, Sanitize(item.Name, item.Value))), structure.TypeTag),
            DictionaryValue dictionary => new DictionaryValue(dictionary.Elements.Select(item =>
                new KeyValuePair<ScalarValue, LogEventPropertyValue>(
                    (ScalarValue)Sanitize(null, item.Key), Sanitize(item.Key.Value as string, item.Value)))
                .GroupBy(item => item.Key).Select(group => group.First())),
            _ => new ScalarValue(Redacted)
        };
    }

    public void Dispose() => destination.Dispose();
}
