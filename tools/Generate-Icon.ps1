param([string]$SourcePng=(Join-Path $PSScriptRoot '..\app\ReleaseBuilder\Assets\release-builder-source.png'))
$ErrorActionPreference='Stop'
$iconAssetDirectory=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\app\ReleaseBuilder\Assets'))
Add-Type -AssemblyName System.Drawing
$iconAssemblyReferences=@('System.Drawing.Common','System.Drawing.Primitives','System.Runtime','System.Collections','System.Drawing')
$iconAssemblyReferences+=Get-ChildItem -Path (Join-Path $PSHOME 'System.Private.Windows*.dll') | Select-Object -ExpandProperty FullName
Add-Type -ReferencedAssemblies $iconAssemblyReferences -TypeDefinition @'
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Collections.Generic;

public static class ReleaseBuilderCoffeeIcon
{
    static Bitmap Resize(Image source,int size)
    {
        var bitmap=new Bitmap(size,size,PixelFormat.Format32bppArgb);
        using(var graphics=Graphics.FromImage(bitmap))
        using(var attributes=new ImageAttributes())
        {
            graphics.Clear(Color.Transparent);
            graphics.CompositingMode=CompositingMode.SourceCopy;
            graphics.CompositingQuality=CompositingQuality.HighQuality;
            graphics.InterpolationMode=InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode=PixelOffsetMode.HighQuality;
            attributes.SetWrapMode(WrapMode.TileFlipXY);
            graphics.DrawImage(source,new Rectangle(0,0,size,size),0,0,source.Width,source.Height,GraphicsUnit.Pixel,attributes);
        }
        return bitmap;
    }
    public static void Save(string sourcePath,string directory)
    {
        Directory.CreateDirectory(directory);
        using(var source=Image.FromFile(sourcePath))
        {
            if(source.Width!=source.Height)throw new InvalidOperationException("Icon source must be square.");
            using(var preview=Resize(source,512))preview.Save(Path.Combine(directory,"release-builder.png"),ImageFormat.Png);
            var sizes=new[]{16,20,24,32,40,48,64,128,256};
            var frames=new List<byte[]>();
            foreach(var size in sizes)
                using(var bitmap=Resize(source,size))
                using(var memory=new MemoryStream())
                {bitmap.Save(memory,ImageFormat.Png);frames.Add(memory.ToArray());}
            using(var writer=new BinaryWriter(File.Create(Path.Combine(directory,"release-builder.ico"))))
            {
                writer.Write((ushort)0);writer.Write((ushort)1);writer.Write((ushort)sizes.Length);
                var offset=6+16*sizes.Length;
                for(var i=0;i<sizes.Length;i++)
                {
                    writer.Write((byte)(sizes[i]==256?0:sizes[i]));writer.Write((byte)(sizes[i]==256?0:sizes[i]));
                    writer.Write((byte)0);writer.Write((byte)0);writer.Write((ushort)1);writer.Write((ushort)32);
                    writer.Write(frames[i].Length);writer.Write(offset);offset+=frames[i].Length;
                }
                foreach(var frame in frames)writer.Write(frame);
            }
        }
    }
}
'@
[ReleaseBuilderCoffeeIcon]::Save([IO.Path]::GetFullPath($SourcePng),$iconAssetDirectory)
Write-Output (Join-Path $iconAssetDirectory 'release-builder.ico')
