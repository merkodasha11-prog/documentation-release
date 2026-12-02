namespace ReleaseBuilder.Core;

public enum SignalStampColor { Red, Black, Green, Blue }

public static class SignalStampColors
{
    public static (byte R, byte G, byte B) Rgb(SignalStampColor color) => color switch
    {
        SignalStampColor.Black => (0, 0, 0),
        SignalStampColor.Green => (22, 139, 72),
        SignalStampColor.Blue => (40, 107, 223),
        _ => (255, 0, 0)
    };
    public static string Label(SignalStampColor color) => color switch
    { SignalStampColor.Black => "Чёрный", SignalStampColor.Green => "Зелёный", SignalStampColor.Blue => "Синий", _ => "Красный" };
}
