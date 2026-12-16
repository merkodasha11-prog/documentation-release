using System.Xml.Linq;
using ReleaseBuilder.Core;

namespace ReleaseBuilder.Engine;

internal static class SheetSetState
{
    internal static void Accept(string sheetSet,string expectedContent,IDictionary<string,string> baseline,XElement result)
    {
        var state=result.Element("SheetSetState") ?? throw new InvalidOperationException("AutoCAD не вернул результат проверки исходной подшивки.");
        var path=(string?)state.Attribute("path");
        if(path is null || !string.Equals(Path.GetFullPath(path),Path.GetFullPath(sheetSet),StringComparison.OrdinalIgnoreCase)
            || (string?)state.Attribute("beforeContent")!=expectedContent || (string?)state.Attribute("afterContent")!=expectedContent
            || !baseline.TryGetValue(sheetSet,out var before) || (string?)state.Attribute("beforeSha256")!=before)
            throw new InvalidOperationException("Исходная подшивка изменилась между публикацией и формированием архива. Повторите выпуск.");
        var after=(string?)state.Attribute("afterSha256");
        if(after is null || after!=ReleaseEngine.HashFile(sheetSet) || SheetSetContent.Fingerprint(sheetSet)!=expectedContent)
            throw new InvalidOperationException("Подшивка изменилась после формирования архива. Повторите выпуск.");
        // Advance only this DST baseline, after checking both the pre-operation
        // raw hash and unchanged content. All other source hashes stay strict.
        baseline[sheetSet]=after;
    }
}
