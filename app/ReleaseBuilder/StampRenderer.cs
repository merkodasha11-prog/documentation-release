using System.Diagnostics;
using System.IO;
using System.Windows.Media.Imaging;
using Windows.Data.Pdf;
using Windows.Storage.Streams;

namespace ReleaseBuilder;

internal static class StampRenderer
{
    internal static async Task<BitmapImage> Render(string pdf,int page,double width,CancellationToken cancellation)
    {
        var directory=Path.Combine(Path.GetDirectoryName(pdf)!,"stamp-images");Directory.CreateDirectory(directory);
        var output=Path.Combine(directory,$"page-{page:000}.png");
        if(!File.Exists(output))
        {
            var start=new ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden};
            foreach(var arg in new[]{"--render-stamp-page",pdf,page.ToString(),((int)Math.Clamp(width*1.5,1400,2600)).ToString(),output})start.ArgumentList.Add(arg);
            using var process=Process.Start(start)??throw new IOException("Не удалось запустить предпросмотр PDF.");
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancellation);timeout.CancelAfter(TimeSpan.FromMinutes(2));
            try
            {
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                if(process.ExitCode!=0)throw new IOException(File.Exists(output+".error.txt")?File.ReadAllText(output+".error.txt"):"Ошибка отрисовки страницы PDF.");
            }
            finally {if(!process.HasExited)process.Kill();}
        }
        var bytes=await File.ReadAllBytesAsync(output,cancellation).ConfigureAwait(false);
        using var source=new MemoryStream(bytes);
        var bitmap=new BitmapImage();
        bitmap.BeginInit();bitmap.CacheOption=BitmapCacheOption.OnLoad;bitmap.StreamSource=source;bitmap.EndInit();bitmap.Freeze();return bitmap;
    }

    // Windows' native renderer can retain PDF resources after closing complex CAD
    // pages. Isolate it in a dedicated, hidden process, copy out the finished PNG,
    // and end that process without letting native finalization hold up the UI.
    internal static async Task RenderAndExit(string pdf,int page,int width,string output)
    {
        try
        {
            var input=new InMemoryRandomAccessStream();var writer=new DataWriter(input.GetOutputStreamAt(0));
            writer.WriteBytes(await File.ReadAllBytesAsync(pdf));await writer.StoreAsync();writer.DetachStream();
            input.Seek(0);var document=await PdfDocument.LoadFromStreamAsync(input);
            var sheet=document.GetPage((uint)page-1);var stream=new InMemoryRandomAccessStream();
            await sheet.RenderToStreamAsync(stream,new PdfPageRenderOptions{DestinationWidth=(uint)width});
            var reader=new DataReader(stream.GetInputStreamAt(0));await reader.LoadAsync((uint)stream.Size);
            var bytes=new byte[checked((int)stream.Size)];reader.ReadBytes(bytes);
            var temp=output+"."+Environment.ProcessId+".tmp";
            await File.WriteAllBytesAsync(temp,bytes);File.Move(temp,output,true);
            Environment.Exit(0);
        }
        catch(Exception ex){File.WriteAllText(output+".error.txt",ex.Message);Environment.Exit(1);}
    }
}
