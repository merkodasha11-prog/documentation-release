using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Xml.Linq;
using Autodesk.AutoCAD.DatabaseServices;

namespace ReleaseBuilder.Cad2024
{
    public sealed partial class Commands
    {
        private static string FileHash(string path)
        {
            using (var stream = File.OpenRead(path))
            using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(stream));
        }
        private static void CheckBoundCopy(string path)
        {
            using (var db = new Database(false, true))
            {
                db.ReadDwgFile(path, FileOpenMode.OpenForReadAndAllShare, true, null);
                using (var transaction = db.TransactionManager.StartTransaction())
                {
                    var blocks = (BlockTable)transaction.GetObject(db.BlockTableId, OpenMode.ForRead);
                    foreach (ObjectId id in blocks)
                    {
                        var record = (BlockTableRecord)transaction.GetObject(id, OpenMode.ForRead);
                        if (record.IsFromExternalReference) throw new InvalidOperationException("В передаваемой копии после привязки осталась DWG-ссылка «" + record.Name + "»: " + path);
                    }
                }
            }
        }
        private static void MissingReference(XElement result, string path, string source)
        {
            var missing = result.Element("MissingReferences");
            if (missing == null) { missing = new XElement("MissingReferences"); result.Add(missing); }
            if (missing.Elements("File").Any(f => string.Equals((string)f.Attribute("path"), path, StringComparison.OrdinalIgnoreCase))) return;
            missing.Add(new XElement("File", new XAttribute("path", path), new XAttribute("source", source ?? "")));
            Trace("Пропущена отсутствующая ссылка: " + path + " (из " + source + ")");
        }
        private static string ReferencePath(string raw, string folder)
        {
            raw = raw.Trim().Trim('"');
            var expected = Path.IsPathRooted(raw) ? Path.GetFullPath(raw) : Path.GetFullPath(Path.Combine(folder, raw));
            if (File.Exists(expected)) return expected;
            var neighbor = Path.Combine(folder, Path.GetFileName(raw));
            return File.Exists(neighbor) ? Path.GetFullPath(neighbor) : expected;
        }
        private static void CollectPublishSources(string path, XElement hashes, HashSet<string> visited, XElement result)
        {
            path = Path.GetFullPath(path);
            if (!visited.Add(path)) return;
            // A missing main sheet remains an error; only referenced files can be omitted.
            hashes.Add(new XElement("File", new XAttribute("path", path), new XAttribute("sha256", FileHash(path))));
            foreach (var reference in ReadCopyReferences(path))
            {
                var target = ReferencePath(reference.Path, Path.GetDirectoryName(path));
                if (File.Exists(target)) CollectPublishSources(target, hashes, visited, result);
                else MissingReference(result, target, path);
            }
        }
        private static string TryPackagedDrawing(string raw, string folder, string package)
        {
            if (!Path.IsPathRooted(raw))
            {
                var relative = Path.GetFullPath(Path.Combine(folder, raw));
                if (IsInsidePackage(relative, package) && File.Exists(relative)) return relative;
            }
            var candidates = Directory.EnumerateFiles(package, "*.dwg", SearchOption.AllDirectories)
                .Where(p => string.Equals(Path.GetFileName(p), Path.GetFileName(raw), StringComparison.OrdinalIgnoreCase)).ToArray();
            if (candidates.Length > 1) throw new InvalidOperationException("В пакете несколько DWG с именем ссылки: " + raw);
            if (candidates.Length == 1) return candidates[0];
            if (Path.IsPathRooted(raw) && File.Exists(raw))
                throw new InvalidOperationException("Существующая DWG-ссылка не вошла в передаваемый пакет: " + raw);
            return null;
        }
    }
}
