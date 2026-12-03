using System.IO;
using System.Text.Json;
using System.Xml.Linq;
using ReleaseBuilder.Core;
using ReleaseBuilder.Engine;

internal static class MissingReferenceChecks
{
    internal static void Run()
    {
        var root=Path.Combine(Path.GetTempPath(),"ReleaseBuilder-missing-"+Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        void Require(bool value,string message){if(!value)throw new InvalidOperationException(message+" Fixtures: "+root);}
        var present=Path.Combine(root,"present.dwg");File.WriteAllText(present,"present");
        var lost=Path.Combine(root,"missing.dwg");var warnings=new MissingReferenceWarnings();
        warnings.Read(new XElement("Result",new XElement("MissingReferences",
            new XElement("File",new XAttribute("path",lost),new XAttribute("source","parent.dwg")),
            new XElement("File",new XAttribute("path",lost.ToUpperInvariant()),new XAttribute("source","other.dwg")),
            new XElement("File",new XAttribute("path",present)))));
        Require(warnings.Files.Count==1 && warnings.Files[0].ReferencedBy=="parent.dwg","Missing-file aggregation changed found files or duplicated paths");
        var packageRoot=Path.Combine(root,"job");
        warnings.Add(Path.Combine(root,"shifted","missing.dwg"),Path.Combine(packageRoot,"package","copy.dwg"));
        warnings.DropPackageAliases(packageRoot);
        Require(warnings.Files.Count==1,"A temporary package alias leaked into persistent warning dependencies");
        var release=new PreparedRelease("out.pdf","out.zip","delivery","release.log",1,[]) {MissingFiles=warnings.Files};
        var loaded=JsonSerializer.Deserialize<PreparedRelease>(JsonSerializer.Serialize(release))!;
        Require(loaded.WarningSummary.Contains("missing.dwg") && !loaded.WarningSummary.Contains("present.dwg"),"Prepared result lost its final warning summary");
        Require(JsonSerializer.Deserialize<PreparedRelease>("{\"Pdf\":\"p\",\"Zip\":\"z\",\"TransferDirectory\":\"d\",\"Log\":\"l\",\"PageCount\":1,\"Updates\":[]}")!.MissingFiles.Count==0,"Old prepared result no longer loads");
        var options=new ReleaseOptions();var missingSignature=ReleaseEngine.Signature([present,lost],options);
        File.WriteAllText(lost,"restored");
        Require(missingSignature!=ReleaseEngine.Signature([present,lost],options),"Restoring a missing reference did not invalidate graphics cache");
        var restored=new MissingReferenceWarnings();restored.Read(new XElement("Result",new XElement("MissingReferences",new XElement("File",new XAttribute("path",lost)))));
        Require(restored.Files.Count==0,"Restored reference still reported as missing");
        var report=Path.Combine(root,"transmittal.txt");
        File.WriteAllText(report,"Missing files:\nC:\\old\\lost-background.dwg\nC:\\old\\lost-image.png\nNotes for users:\n");
        var absent=ReleaseEngine.ValidateTransmittalAssets(root,options);
        Require(absent.Length==2 && absent.Any(p=>p.EndsWith("lost-background.dwg")),"Transmittal references were not returned as warnings");
        Console.WriteLine("PASS missing-reference aggregation, found files, final summary, JSON compatibility, restored-reference cache invalidation and transmittal warnings. Fixtures: "+root);
    }
}
