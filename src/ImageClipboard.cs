using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ImageCopy {
    // Keep the clipboard open only to snapshot or publish the native formats.
    // All file I/O and encoding happen outside that interval.
    internal static class ImageClipboard {
        const uint Bitmap=2, Dib=8, Drop=15;
        const int MaxBytes=128*1024*1024;
        const long MaxPixels=48000000;
        [DllImport("user32.dll")] static extern bool OpenClipboard(IntPtr owner);
        [DllImport("user32.dll")] static extern bool CloseClipboard();
        [DllImport("user32.dll")] static extern bool EmptyClipboard();
        [DllImport("user32.dll")] static extern bool IsClipboardFormatAvailable(uint format);
        [DllImport("user32.dll")] static extern IntPtr GetClipboardData(uint format);
        [DllImport("user32.dll")] static extern IntPtr SetClipboardData(uint format,IntPtr data);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern uint RegisterClipboardFormat(string name);
        [DllImport("user32.dll")] internal static extern uint GetClipboardSequenceNumber();
        [DllImport("kernel32.dll")] static extern IntPtr GlobalAlloc(uint flags,UIntPtr size);
        [DllImport("kernel32.dll")] static extern IntPtr GlobalLock(IntPtr handle);
        [DllImport("kernel32.dll")] static extern bool GlobalUnlock(IntPtr handle);
        [DllImport("kernel32.dll")] static extern UIntPtr GlobalSize(IntPtr handle);
        [DllImport("kernel32.dll")] static extern IntPtr GlobalFree(IntPtr handle);
        [DllImport("shell32.dll",CharSet=CharSet.Unicode)] static extern uint DragQueryFile(IntPtr handle,uint index,StringBuilder path,uint size);
        static readonly uint PNG=RegisterClipboardFormat("PNG"), Mime=RegisterClipboardFormat("image/png");
        static async Task Open(Window window,CancellationToken stop) {
            var hwnd=new WindowInteropHelper(window).Handle;
            if(hwnd==IntPtr.Zero)throw new InvalidOperationException("窗口尚未就绪。");
            for(int i=0;i<10;i++) {
                stop.ThrowIfCancellationRequested();
                if(OpenClipboard(hwnd))return;
                await Task.Delay(25+8*i,stop);
            }
            throw new IOException("剪贴板正被其他程序占用，请稍后重试。");
        }
        static byte[] PngData(uint format) {
            if(format==0 || !IsClipboardFormatAvailable(format))return null;
            var handle=GetClipboardData(format);
            if(handle==IntPtr.Zero)return null;
            ulong length=GlobalSize(handle).ToUInt64();
            if(length<33 || length>MaxBytes)return null;
            var p=GlobalLock(handle);
            if(p==IntPtr.Zero)return null;
            try {
                if(Marshal.ReadInt32(p)!=unchecked((int)0x474e5089) || Marshal.ReadInt32(p,4)!=0x0a1a0a0d)return null;
                byte[] raw=new byte[(int)length];
                Marshal.Copy(p,raw,0,raw.Length);
                return raw;
            } finally {GlobalUnlock(handle);}
        }
        static string[] PathList() {
            if(!IsClipboardFormatAvailable(Drop))return null;
            var h=GetClipboardData(Drop);
            if(h==IntPtr.Zero)return null;
            uint n=DragQueryFile(h,UInt32.MaxValue,null,0);
            if(n>100000)throw new IOException("文件太多，请分批粘贴。");
            var paths=new List<string>();
            for(uint i=0;i<n;i++) {
                uint len=DragQueryFile(h,i,null,0);
                if(len==0 || len>32767)continue;
                var s=new StringBuilder((int)len+1);
                if(DragQueryFile(h,i,s,len+1)>0)paths.Add(s.ToString());
            }
            return paths.Count==0?null:paths.ToArray();
        }
        static void SizeCheck(BitmapSource image) {
            if(image.PixelWidth<=0 || image.PixelHeight<=0 || (long)image.PixelWidth*image.PixelHeight>MaxPixels)
                throw new InvalidDataException("图片尺寸过大，请用「添加图片」导入文件。");
        }
        internal sealed class Input {
            internal uint Sequence;
            internal string[] Paths;
            internal byte[] Png;
            internal BitmapSource Pixels;
            internal Item Save(CancellationToken stop) {
                stop.ThrowIfCancellationRequested();
                if(Png!=null) {
                    using(var ms=new MemoryStream(Png,false)) {
                        var decoder=new PngBitmapDecoder(ms,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.None);
                        SizeCheck(decoder.Frames[0]);
                    }
                }
                string root=Environment.GetFolderPath(Environment.SpecialFolder.MyPictures,Environment.SpecialFolderOption.DoNotVerify);
                if(String.IsNullOrWhiteSpace(root))root=Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                if(String.IsNullOrWhiteSpace(root))throw new IOException("未找到系统图片目录。");
                string file=Path.Combine(Path.GetTempPath(),"粘贴图片_"+DateTime.Now.ToString("yyyyMMdd_HHmmss_fff")+"_"+Guid.NewGuid().ToString("N").Substring(0,6)+".png");
                bool created=false;
                FileStream owner=null;
                try {
                    using(var stream=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                        created=true;
                        if(Png!=null)stream.Write(Png,0,Png.Length);
                        else Encode(Pixels,stream);
                    }
                    stop.ThrowIfCancellationRequested();
                    // The last handle closing also cleans up after an unexpected exit.
                    owner=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete,4096,FileOptions.DeleteOnClose);
                    var item=new Item(new FileInfo(file),root,"",owner);
                    created=false;
                    return item;
                } finally {
                    if(created) {
                        if(owner!=null)owner.Dispose();
                        try{File.Delete(file);}catch(IOException){}catch(UnauthorizedAccessException){}
                    }
                }
            }
        }
        internal static async Task<Input> Read(Window window,CancellationToken stop) {
            var input=new Input();
            await Open(window,stop);
            try {
                input.Paths=PathList();
                if(input.Paths!=null)return input;
                input.Png=PngData(PNG)??PngData(Mime);
                if(input.Png!=null)return input;
                // Windows synthesizes CF_BITMAP for CF_DIB and CF_DIBV5 sources.
                if(IsClipboardFormatAvailable(Bitmap)) {
                    var handle=GetClipboardData(Bitmap);
                    if(handle!=IntPtr.Zero) {
                        var source=Imaging.CreateBitmapSourceFromHBitmap(handle,IntPtr.Zero,Int32Rect.Empty,BitmapSizeOptions.FromEmptyOptions());
                        SizeCheck(source);
                        var pixels=new WriteableBitmap(source);
                        pixels.Freeze();input.Pixels=pixels;
                        return input;
                    }
                }
                return null;
            } finally {
                // Delayed rendering may update the sequence during GetClipboardData.
                // Capture it before releasing the clipboard to other applications.
                try{input.Sequence=GetClipboardSequenceNumber();}finally{CloseClipboard();}
            }
        }
        static void Encode(BitmapSource image,Stream output) {
            var encoder=new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));encoder.Save(output);
        }
        static byte[] DropData(string[] paths) {
            byte[] names=Encoding.Unicode.GetBytes(String.Join("\0",paths)+"\0\0");
            byte[] data=new byte[20+names.Length];
            data[0]=20;data[16]=1; // DROPFILES.pFiles and fWide
            Buffer.BlockCopy(names,0,data,20,names.Length);
            return data;
        }
        static BitmapSource Orient(BitmapFrame frame) {
            try {
                var meta=frame.Metadata as BitmapMetadata;
                if(meta==null)return frame;
                int orientation=Convert.ToInt32(meta.GetQuery("/app1/ifd/{ushort=274}")??meta.GetQuery("/ifd/{ushort=274}"));
                var tx=new TransformGroup();
                if(orientation==2 || orientation==4 || orientation==5 || orientation==7)tx.Children.Add(new ScaleTransform(-1,1));
                if(orientation==3 || orientation==4)tx.Children.Add(new RotateTransform(180));
                if(orientation==6 || orientation==7)tx.Children.Add(new RotateTransform(90));
                if(orientation==5 || orientation==8)tx.Children.Add(new RotateTransform(270));
                if(tx.Children.Count>0)return new TransformedBitmap(frame,tx);
            }catch(Exception){}
            return frame;
        }
        // A bottom-up, padded 24-bit DIB for applications without PNG support.
        // PNG stays transparent. Composite the legacy bitmap on white.
        static byte[] LegacyDib(BitmapSource source,CancellationToken stop) {
            int w=source.PixelWidth,h=source.PixelHeight;
            int stride=checked((w*3+3)&~3);
            byte[] data=new byte[checked(40+stride*h)];
            using(var header=new BinaryWriter(new MemoryStream(data))) {
                header.Write(40);header.Write(w);header.Write(h);
                header.Write((ushort)1);header.Write((ushort)24);header.Write(0);header.Write(stride*h);
            }
            var pixels=new FormatConvertedBitmap(source,PixelFormats.Pbgra32,null,0);
            const int chunk=64;
            byte[] line=new byte[w*4*Math.Min(chunk,h)];
            for(int y=0;y<h;y+=chunk) {
                stop.ThrowIfCancellationRequested();
                int rows=Math.Min(chunk,h-y);
                pixels.CopyPixels(new Int32Rect(0,y,w,rows),line,w*4,0);
                for(int r=0;r<rows;r++) {
                    int k=40+(h-y-r-1)*stride;
                    for(int i=r*w*4,end=i+w*4;i<end;i+=4) {
                        int white=255-line[i+3];
                        data[k++]=(byte)(line[i]+white);
                        data[k++]=(byte)(line[i+1]+white);
                        data[k++]=(byte)(line[i+2]+white);
                    }
                }
            }
            return data;
        }
        sealed class Block : IDisposable {
            internal uint Format;
            IntPtr handle;
            internal Block(uint format,byte[] bytes) {
                Format=format;
                handle=GlobalAlloc(0x42,(UIntPtr)(uint)bytes.Length);
                if(handle==IntPtr.Zero)throw new OutOfMemoryException();
                try {
                    var ptr=GlobalLock(handle);
                    if(ptr==IntPtr.Zero)throw new OutOfMemoryException();
                    try{Marshal.Copy(bytes,0,ptr,bytes.Length);}finally{GlobalUnlock(handle);}
                }catch{Dispose();throw;}
            }
            internal bool Transfer() {
                if(Format==0 || SetClipboardData(Format,handle)==IntPtr.Zero)return false;
                handle=IntPtr.Zero;return true; // Windows now owns this block.
            }
            public void Dispose(){if(handle!=IntPtr.Zero){GlobalFree(handle);handle=IntPtr.Zero;}}
        }
        internal sealed class Output : IDisposable {
            readonly List<Block> blocks=new List<Block>();
            internal bool HasPixels,HasFiles;
            internal void Prepare(string[] paths,bool filesOnly,CancellationToken stop) {
                foreach(var path in paths) {
                    stop.ThrowIfCancellationRequested();
                    if(!File.Exists(Files.ForIO(path)))throw new FileNotFoundException();
                }
                var files=new Block(Drop,DropData(paths));
                blocks.Add(files);
                if(filesOnly||paths.Length!=1)return;
                try {
                    using(var source=new FileStream(Files.ForIO(paths[0]),FileMode.Open,FileAccess.Read,FileShare.Read)) {
                        if(source.Length>MaxBytes)return;
                        var opts=BitmapCreateOptions.PreservePixelFormat|BitmapCreateOptions.IgnoreColorProfile;
                        var decoder=BitmapDecoder.Create(source,opts,BitmapCacheOption.None);
                        var frame=decoder.Frames[0];
                        SizeCheck(frame);
                        var image=Orient(frame);
                        stop.ThrowIfCancellationRequested();
                        byte[] png;
                        using(var ms=new MemoryStream()) {
                            if(decoder is PngBitmapDecoder) {source.Position=0;source.CopyTo(ms);}
                            else Encode(image,ms);
                            png=ms.ToArray();
                        }
                        if(PNG!=0)blocks.Insert(0,new Block(PNG,png));
                        stop.ThrowIfCancellationRequested();
                        blocks.Insert(blocks.Count-1,new Block(Dib,LegacyDib(image,stop)));
                    }
                }catch(OperationCanceledException){throw;}
                catch(Exception){ /* Formats without a WIC decoder can still be pasted as files. */ }
            }
            internal async Task<bool> Publish(Window window,uint? expected,CancellationToken stop) {
                await Open(window,stop);
                try {
                    if(expected.HasValue && GetClipboardSequenceNumber()!=expected.Value)return false;
                    if(!EmptyClipboard())throw new IOException("无法写入剪贴板，请重试。");
                    foreach(var b in blocks)if(b.Transfer()) {
                        if(b.Format==Drop)HasFiles=true;else HasPixels=true;
                    }
                    if(!HasFiles && !HasPixels)throw new IOException("复制失败，请稍后重试。");
                    return true;
                }finally{CloseClipboard();}
            }
            public void Dispose(){foreach(var b in blocks)b.Dispose();blocks.Clear();}
        }
    }
}
