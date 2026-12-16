using System.IO;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using ReleaseBuilder.Core;
using ReleaseBuilder.Engine;

internal static class SheetSetContentChecks
{
    internal static void Run(string job,string directory)
    {
        Directory.CreateDirectory(directory);var count=0;
        void Require(bool value,string message){count++;if(!value)throw new InvalidOperationException(message);}
        static byte[] Encode(string xml)=>Encoding.UTF8.GetBytes(xml).Select(b=>b==10?(byte)131:b==9?(byte)134:unchecked((byte)(((b-111)&255)^29))).ToArray();
        const string xml="<AcSmDatabase ID='database'><AcSmProp propname='FileRevision'>10</AcSmProp><AcSmProp propname='DbFingerPrint'>old</AcSmProp><AcSmProp propname='DbVersion'>1.1</AcSmProp><AcSmSheetSet ID='set'><AcSmCustomPropertyValue propname='TransmittalSetups'><AcSmProp propname='BindXref'>1</AcSmProp></AcSmCustomPropertyValue><AcSmSheet ID='a'><AcSmProp propname='Number'>2</AcSmProp><AcSmProp propname='Title'>Общие данные</AcSmProp><AcSmProp propname='FileName'>01.dwg</AcSmProp><AcSmProp propname='DoNotPlot'>0</AcSmProp><AcSmCustomPropertyValue propname='FileRevision'><AcSmProp propname='Value'>custom</AcSmProp></AcSmCustomPropertyValue></AcSmSheet><AcSmSheet ID='b'><AcSmProp propname='Number'>3</AcSmProp></AcSmSheet></AcSmSheetSet></AcSmDatabase>";
        var before=Encode(xml);var semantic=SheetSetContent.Fingerprint(before);
        var service=xml.Replace(">10<",">11<").Replace(">old<",">new<");var after=Encode(service);
        Require(semantic==SheetSetContent.Fingerprint(after),"Native save markers triggered a content change");
        foreach(var change in new[]{xml.Replace("Общие данные","Изменённый лист"),xml.Replace("01.dwg","other.dwg"),xml.Replace(">2<",">7<"),xml.Replace("DoNotPlot'>0","DoNotPlot'>1"),xml.Replace("BindXref'>1","BindXref'>0"),xml.Replace(">custom<",">modified<"),xml.Replace(">1.1<",">1.2<")})
            Require(semantic!=SheetSetContent.Fingerprint(Encode(change)),"A real sheet/configuration edit was ignored");
        var reordered=XDocument.Parse(xml);var set=reordered.Root!.Element("AcSmSheetSet")!;var sheet=set.Elements("AcSmSheet").First();sheet.Remove();set.Add(sheet);
        Require(semantic!=SheetSetContent.Fingerprint(Encode(reordered.ToString(SaveOptions.DisableFormatting))),"Sheet order edit was ignored");
        var path=Path.Combine(directory,"fixture.dst");File.WriteAllBytes(path,before);var rawBefore=ReleaseEngine.HashFile(path);
        var other=Path.Combine(directory,"other.dwg");File.WriteAllText(other,"drawing");var baseline=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase){{path,rawBefore},{other,ReleaseEngine.HashFile(other)}};
        File.WriteAllBytes(path,after);var rawAfter=ReleaseEngine.HashFile(path);
        XElement Receipt()=>new("Result",new XElement("SheetSetState",new XAttribute("path",path),new XAttribute("beforeSha256",rawBefore),new XAttribute("afterSha256",rawAfter),new XAttribute("beforeContent",semantic),new XAttribute("afterContent",semantic)));
        SheetSetState.Accept(path,semantic,baseline,Receipt());
        Require(rawBefore!=rawAfter && baseline[path]==rawAfter,"Validated metadata save did not advance final DST baseline");
        Require(baseline[other]==ReleaseEngine.HashFile(other),"Another source baseline was changed");
        void Rejected(Action action,string message){try{action();throw new Exception(message);}catch(InvalidOperationException){Require(true,message);}}
        var wrongBaseline=new Dictionary<string,string>{{path,rawAfter}};
        Rejected(()=>SheetSetState.Accept(path,semantic,wrongBaseline,Receipt()),"Unrecorded pre-operation change accepted");
        var originalBaseline=new Dictionary<string,string>{{path,rawBefore}};
        var wrongPath=Receipt();wrongPath.Element("SheetSetState")!.SetAttributeValue("path",other);
        Rejected(()=>SheetSetState.Accept(path,semantic,originalBaseline,wrongPath),"Another DST receipt accepted");
        Rejected(()=>SheetSetState.Accept(path,semantic,originalBaseline,new XElement("Result")),"Missing receipt accepted");
        File.WriteAllBytes(path,Encode(service.Replace("Общие данные","Changed after receipt")));
        Rejected(()=>SheetSetState.Accept(path,semantic,originalBaseline,Receipt()),"Post-operation content change accepted");

        var request=JsonSerializer.Deserialize<ReleaseRequest>(File.ReadAllText(Path.Combine(job,"request.json")))!;
        var source=request.Options.SheetSet;var actualBefore=ReleaseEngine.HashFile(source);var actualContent=SheetSetContent.Fingerprint(source);
        var native=NativeGraphicsPackage.Open(Path.Combine(job,"graphics-transmittal.zip"),"Редактируемый формат",CancellationToken.None);
        var graph=Path.Combine(job,"parts",request.Options.Code+".ГЧ.pdf");var pages=PdfService.Count(graph);
        var prepared=XDocument.Load(Directory.GetFiles(job,"*.xml.result.xml").Single(p=>XDocument.Load(p).Root!.Element("SourceHashes") is not null));
        var sourceHashes=prepared.Root!.Element("SourceHashes")!.Elements("File").ToArray();
        var changes=sourceHashes.Where(f=>!File.Exists((string)f.Attribute("path")!)||ReleaseEngine.HashFile((string)f.Attribute("path")!)!=((string)f.Attribute("sha256")!).Replace("-","")).Select(f=>(string)f.Attribute("path")!).ToArray();
        Require(pages==3 && native.FileCount>0,"Failed run has no valid PDF/native ZIP artifacts");
        Require(changes.Length==1 && string.Equals(changes[0],source,StringComparison.OrdinalIgnoreCase),"Unexpected changed sources in failed run");
        Require(ReleaseEngine.HashFile(source)==actualBefore,"Read-only diagnostic changed the source DST");
        var report=new{Assertions=count,Job=job,PublishedGraphicsPages=pages,NativeZipFiles=native.FileCount,PublishedSources=sourceHashes.Length,ChangedSources=changes,
            CurrentDstContentFingerprint=actualContent,SourceDstUnchangedByDiagnostic=true,DeliveryNotWritten=true,
            Limitation="Pre-eTransmit DST bytes were not captured in the failed 1.0.2 run; only its raw hash is available. Full native eTransmit was not rerun."};
        File.WriteAllText(Path.Combine(directory,"verification.json"),JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true}));
        Console.WriteLine($"PASS {count} DST content/baseline checks; real failed run: {pages} PDF pages, {native.FileCount} native ZIP files, {sourceHashes.Length} sources, only DST raw hash changed. No source/delivery writes.");
    }
}
