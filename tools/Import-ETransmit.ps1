param(
    [string]$AutoCADDir = 'C:\Program Files\Autodesk\AutoCAD 2024',
    [string]$Output = (Join-Path $PSScriptRoot '..\app\ReleaseBuilder.Cad2024\obj\Interop\ReleaseBuilder.ETransmit.Interop.dll')
)
$ErrorActionPreference = 'Stop'
# Run under Windows PowerShell (.NET Framework), not PowerShell Core.
# LoadTypeLibEx with REGKIND_NONE reads the installed TLB without registering it.
$transmitTypeLibrary = Join-Path ([Environment]::GetFolderPath('CommonProgramFiles')) 'Autodesk Shared\AcETransmit20.tlb'
$sheetInteropPath = Join-Path $AutoCADDir 'AcSmComponents.Interop.dll'
if (-not (Test-Path -LiteralPath $transmitTypeLibrary -PathType Leaf)) { throw 'Не найдена AcETransmit20.tlb.' }
if (-not (Test-Path -LiteralPath $sheetInteropPath -PathType Leaf)) { throw 'Не найдена AcSmComponents.Interop.dll.' }
$Output = [IO.Path]::GetFullPath($Output)
[IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($Output)) | Out-Null
$importNewestInput = @((Get-Item -LiteralPath $transmitTypeLibrary).LastWriteTimeUtc, (Get-Item -LiteralPath $sheetInteropPath).LastWriteTimeUtc, (Get-Item -LiteralPath $PSCommandPath).LastWriteTimeUtc) | Sort-Object -Descending | Select-Object -First 1
if ((Test-Path -LiteralPath $Output) -and (Get-Item -LiteralPath $Output).LastWriteTimeUtc -ge $importNewestInput) { return }
Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using TYPELIBATTR = System.Runtime.InteropServices.ComTypes.TYPELIBATTR;

public static class ReleaseBuilderInteropImport
{
    [DllImport("oleaut32.dll", CharSet=CharSet.Unicode, PreserveSig=false)]
    private static extern void LoadTypeLibEx(string file, int registration, out ITypeLib library);

    private sealed class Notifications : ITypeLibImporterNotifySink
    {
        private readonly Assembly sheetInterop;
        public Notifications(string path) { sheetInterop = Assembly.LoadFrom(path); }
        public void ReportEvent(ImporterEventKind kind, int code, string text)
        {
            if (kind == ImporterEventKind.ERROR_REFTOINVALIDTYPELIB) throw new InvalidOperationException(text);
            if (kind != ImporterEventKind.NOTIF_TYPECONVERTED) Console.WriteLine(text);
        }
        public Assembly ResolveRef(object reference)
        {
            var library = (ITypeLib)reference; IntPtr pointer; library.GetLibAttr(out pointer);
            try
            {
                var attr = (TYPELIBATTR)Marshal.PtrToStructure(pointer,typeof(TYPELIBATTR));
                if (attr.guid == Marshal.GetTypeLibGuidForAssembly(sheetInterop)) return sheetInterop;
                throw new InvalidOperationException("Неизвестная зависимость TLB: " + attr.guid);
            }
            finally { library.ReleaseTLibAttr(pointer); }
        }
    }
    public static void Generate(string source, string sheets, string output)
    {
        ITypeLib library; LoadTypeLibEx(source,2,out library);
        try
        {
            var converter = new TypeLibConverter();
            var assembly = (AssemblyBuilder)converter.ConvertTypeLibToAssembly(library,output,TypeLibImporterFlags.None,
                new Notifications(sheets),null,null,"ReleaseBuilder.ETransmitInterop",null);
            assembly.Save(Path.GetFileName(output));
        }
        finally { Marshal.FinalReleaseComObject(library); }
    }
}
'@
[ReleaseBuilderInteropImport]::Generate($transmitTypeLibrary, $sheetInteropPath, $Output)
Write-Output $Output
