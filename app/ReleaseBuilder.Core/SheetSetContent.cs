using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace ReleaseBuilder.Core
{
    // Read only. Native eTransmit saves the original DST and updates its save
    // revision/fingerprint even when all sheet-set data remains identical.
    public static class SheetSetContent
    {
        public static string Fingerprint(string path) => Fingerprint(File.ReadAllBytes(path));
        public static string Fingerprint(byte[] bytes)
        {
            var xml = new byte[bytes.Length];
            for (var i = 0; i < bytes.Length; i++)
            {
                // DST byte substitution: XML = ((DST XOR 0x1D) + 111) mod 256,
                // with separate TAB/LF substitutions. No AutoCAD instance needed.
                var value = bytes[i];
                xml[i] = value == 131 || value == 135 ? (byte)10 : value == 134 ? (byte)9 : unchecked((byte)((value ^ 29) + 111));
            }
            using (var input = new StringReader(new UTF8Encoding(false, true).GetString(xml)))
            using (var reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 16000000 }))
            {
                var doc = XDocument.Load(reader);
                if (doc.Root == null || doc.Root.Name != "AcSmDatabase") throw new InvalidDataException("Не удалось прочитать содержимое подшивки DST.");
                // Exclude exactly two root save markers, never similarly named
                // sheet/custom properties or transmittal/printing configuration.
                doc.Root.Elements("AcSmProp").Where(e => e.Attribute("propname")?.Value == "FileRevision" || e.Attribute("propname")?.Value == "DbFingerPrint").Remove();
                foreach (var element in doc.Root.DescendantsAndSelf()) element.ReplaceAttributes(element.Attributes().OrderBy(a => a.Name.ToString(), StringComparer.Ordinal).ToArray());
                using (var sha = SHA256.Create())
                    return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(doc.Root.ToString(SaveOptions.DisableFormatting)))).Replace("-", "");
            }
        }
    }
}
