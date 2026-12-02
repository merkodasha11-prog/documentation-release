namespace ReleaseBuilder.Core;

public static class SignalStampText
{
    public const string Default = "Сигнальный экземпляр\nБез заключения\nГАУ \"Мосгосэкспертиза\"";
    public static string Normalize(string? text) => (text ?? Default).Replace("\r\n", "\n").Replace('\r', '\n');
}
