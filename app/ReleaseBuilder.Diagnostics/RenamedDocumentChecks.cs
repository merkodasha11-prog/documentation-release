using System.IO;
using System.Text.Json;
using ReleaseBuilder.Core;
using ReleaseBuilder.Engine;

internal static class RenamedDocumentChecks
{
    internal static void InspectSavedProject(string root,string profileFile)
    {
        var profile=new ProfileStore(profileFile).Load().Single(p=>string.Equals(p.Root,root,StringComparison.OrdinalIgnoreCase));
        var options=profile.Release ?? throw new InvalidOperationException("Нет сохранённого состава");
        var inspection=WorkspaceInspector.Inspect(root,profile.ManualStage,options.SourceFolders);
        PlanService.ReconcileSources(inspection,options);
        var documents=options.Blocks.Where(b=>b.Kind==BlockKind.Word).ToArray();
        if(documents.Any(b=>!File.Exists(b.Source)))throw new InvalidOperationException("Не все переименованные документы сопоставлены");
        Console.WriteLine(JsonSerializer.Serialize(new { ProfileWasNotSaved=true,WordDocuments=documents.Select(b=>new {b.Name,b.Source,b.Included}),
            MissingDocumentErrors=PlanService.Validate(inspection,options,false,"").Where(e=>e.StartsWith("Не найден документ:")).ToArray() },new JsonSerializerOptions {WriteIndented=true,Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping}));
    }
    internal static void Run()
    {
        var root=Path.Combine(Path.GetTempPath(),"ReleaseBuilder-renamed-"+Guid.NewGuid().ToString("N"),"02_РД","Volume");
        var word=Path.Combine(root,"РЕД","01_DOC");Directory.CreateDirectory(word);Directory.CreateDirectory(Path.Combine(root,"PDF"));
        string Doc(string name){var path=Path.Combine(word,name);File.WriteAllText(path,"synthetic fixture");return path;}
        var title=Doc("00. Титул.docx");var cover=Doc("01. Обложка.docx");
        var inspection=WorkspaceInspector.Inspect(root);var options=PlanService.Create(inspection);
        var titleBlock=options.Blocks.Single(b=>b.Source==title);var coverBlock=options.Blocks.Single(b=>b.Source==cover);
        titleBlock.Included=false;coverBlock.Name="Моя обложка";
        var custom=new ReleaseBlock{Kind=BlockKind.Pdf,Source=Path.Combine(root,"Вставка.pdf"),Name="Вставка"};options.Blocks.Insert(1,custom);
        options.StampText="Пользовательский штамп";options.ExpertWorkbook="manual.xlsx";
        options.StampPositions[PdfService.StampKey(titleBlock,0)]=new(.2,.3);
        options.StampPositions[PdfService.StampKey(coverBlock,1)]=new(.7,.8);
        var newTitle=Path.Combine(word,"01. Титул.docx");var newCover=Path.Combine(word,"00. Обложка.docx");
        File.Move(title,newTitle);File.Move(cover,newCover);
        PlanService.ReconcileSources(WorkspaceInspector.Inspect(root),options);
        void Require(bool test,string message){if(!test)throw new InvalidOperationException(message+" Fixtures: "+root);}
        Require(options.Blocks.Where(b=>b.Kind==BlockKind.Word).Select(b=>b.Source).SequenceEqual(new[]{newCover,newTitle}),"Renumbered Word files were not reordered");
        Require(!titleBlock.Included && titleBlock.Source==newTitle && titleBlock.Name=="01. Титул","Title settings did not follow rename");
        Require(coverBlock.Name=="Моя обложка" && options.Blocks.IndexOf(custom)==1,"Custom label or PDF position was lost");
        Require(options.StampPositions[PdfService.StampKey(titleBlock,0)]==new StampPosition(.2,.3)
            && options.StampPositions[PdfService.StampKey(coverBlock,1)]==new StampPosition(.7,.8),"Stamp positions did not follow documents");
        Require(options.ExpertWorkbook=="manual.xlsx"&&options.StampText=="Пользовательский штамп","Unrelated settings changed");
        var before=JsonSerializer.Serialize(options);PlanService.ReconcileSources(WorkspaceInspector.Inspect(root),options);
        Require(JsonSerializer.Serialize(options)==before,"Repeated inspection changed an unchanged plan");
        var manual=options.Blocks.Where(b=>b.Kind==BlockKind.Word).Reverse().ToArray();options.Blocks.RemoveAll(b=>b.Kind==BlockKind.Word);options.Blocks.InsertRange(0,manual);
        PlanService.ReconcileSources(WorkspaceInspector.Inspect(root),options);
        Require(options.Blocks.Where(b=>b.Kind==BlockKind.Word).SequenceEqual(manual),"Unchanged filenames overrode manual order");
        var newDocument=Doc("010. Приложение.docx");
        PlanService.ReconcileSources(WorkspaceInspector.Inspect(root),options);
        Require(options.Blocks.Any(b=>b.Source==newDocument),"A new document was silently omitted");
        PlanService.ReconcileSources(WorkspaceInspector.Inspect(root),options,true);
        Require(options.Blocks.Where(b=>b.Kind==BlockKind.Word).Select(b=>Path.GetFileName(b.Source)).SequenceEqual(new[]{"00. Обложка.docx","01. Титул.docx","010. Приложение.docx"}),"Explicit folder refresh failed to add and sort Word files");
        File.Move(newTitle,Path.Combine(word,"02. Совсем другое имя.docx"));
        PlanService.ReconcileSources(WorkspaceInspector.Inspect(root),options);
        Require(titleBlock.Source==Path.Combine(word,"02. Совсем другое имя.docx"),"Fingerprint failed to recognize a fully renamed document");
        var ambiguousOld=Doc("003. Общие данные.docx");
        var ambiguousPlan=PlanService.Create(WorkspaceInspector.Inspect(root));
        var ambiguousBlock=ambiguousPlan.Blocks.Single(b=>b.Source==ambiguousOld);
        File.Move(ambiguousOld,Path.Combine(word,"004. Общие данные.docx"));Doc("005. Общие данные.docx");
        PlanService.ReconcileSources(WorkspaceInspector.Inspect(root),ambiguousPlan);
        Require(ambiguousBlock.Source==ambiguousOld,"Ambiguous matching silently picked a document");
        Console.WriteLine("PASS renumbered Word recovery, natural order, excluded documents, custom inserts/labels, stamp positions, idempotence, manual order and explicit refresh. Fixtures: "+root);
    }
}
