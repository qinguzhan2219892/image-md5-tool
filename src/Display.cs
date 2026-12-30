using System;
using System.ComponentModel;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ImageCopy {
    internal enum Phase { Pending, Active, Complete, Failed }
    internal sealed class Entry : INotifyPropertyChanged {
        internal readonly Item File;
        internal string Old, OnDisk, Problem;
        internal Outcome Result;
        internal Phase Status;
        WeakReference preview;
        bool trying,unsupported;
        static readonly SemaphoreSlim Slots=new SemaphoreSlim(2,2);
        public Entry(Item file){File=file;}
        public event PropertyChangedEventHandler PropertyChanged;
        void Notify(string property) {
            var listener=PropertyChanged;
            if(listener!=null)listener(this,new PropertyChangedEventArgs(property));
        }
        internal void Refresh() {Notify("");}
        public string Name {get{return File.Name;}}
        public string Extension {get{return Path.GetExtension(File.Name).TrimStart('.').ToUpperInvariant();}}
        public string Detail {get{return Extension+"  ·  "+Files.SizeString(File.Size);}}
        public string PathTip {get{return (File.FromClipboard?"从剪贴板粘贴的图片":File.FilePath)+(OnDisk==null?"":"\n副本  "+OnDisk);}}
        public string State {
            get {
                switch(Status) {
                    case Phase.Active:return "处理中";
                    case Phase.Complete:return "已更换";
                    case Phase.Failed:return "失败";
                    default:return "待处理";
                }
            }
        }
        public string StateInk {get{return Status==Phase.Complete?"#078064":Status==Phase.Failed?"#BF3946":Status==Phase.Active?"#275EE8":"#6D7B92";}}
        public string StateBackground {get{return Status==Phase.Complete?"#E3F7EF":Status==Phase.Failed?"#FFF0F0":Status==Phase.Active?"#E9EFFF":"#F0F3F8";}}
        public string StateTip {get{return Status==Phase.Failed?Problem:(Status==Phase.Complete?"已验证两个 MD5 不同\n"+OnDisk:State);}}
        public string NewBrush {get{return HasNew?"#136F5B":"#8A99B1";}}
        public string OldText {get{return Old??"—";}}
        public string NewText {get{return Result==null?"—":Result.Current;}}
        public string Error {get{return Problem??"";}}
        public bool HasOld {get{return Old!=null;}}
        public bool HasNew {get{return Result!=null && Status==Phase.Complete;}}
        public string OldTip {get{return HasOld?Old+"\n单击复制原 MD5":null;}}
        public string NewTip {get{return HasNew?NewText+"\n单击复制新 MD5":null;}}
        public Visibility ErrorVisible {get{return Status==Phase.Failed?Visibility.Visible:Visibility.Collapsed;}}
        public Visibility ValuesVisible {get{return Status==Phase.Failed?Visibility.Collapsed:Visibility.Visible;}}
        public ImageSource Thumbnail {
            get {
                var source=preview==null?null:preview.Target as ImageSource;
                if(source==null && !unsupported && !trying)RequestPreview();
                return source;
            }
        }
        public Visibility ThumbVisible {get{return Thumbnail==null?Visibility.Collapsed:Visibility.Visible;}}
        // Decode only visible, moderate sized files. Large or unsupported pictures keep a format badge.
        // This preview is separate from the editing path and is never used to encode output.
        async void RequestPreview() {
            if(File.Size<12 || File.Size>24L*1024*1024){unsupported=true;return;}
            trying=true;
            var dispatcher=Dispatcher.CurrentDispatcher;
            try {
                await Slots.WaitAsync();
                BitmapSource bitmap;
                try {
                    bitmap=await Task.Run<BitmapSource>(delegate{
                        using(var stream=new FileStream(Files.ForIO(File.FilePath),FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)) {
                            var flags=BitmapCreateOptions.IgnoreColorProfile|BitmapCreateOptions.PreservePixelFormat;
                            var decoder=BitmapDecoder.Create(stream,flags,BitmapCacheOption.None);
                            var frame=decoder.Frames[0];
                            int w=frame.PixelWidth,h=frame.PixelHeight;
                            if(w<1 || h<1 || (long)w*h>48000000 || w>30000 || h>30000)return null;
                            double scale=Math.Min(1.0,88.0/Math.Max(w,h));
                            stream.Position=0;
                            var bitmapImage=new BitmapImage();
                            bitmapImage.BeginInit();bitmapImage.CreateOptions=BitmapCreateOptions.IgnoreColorProfile;
                            bitmapImage.CacheOption=BitmapCacheOption.OnLoad;
                            bitmapImage.DecodePixelWidth=Math.Max(1,(int)(w*scale));
                            bitmapImage.DecodePixelHeight=Math.Max(1,(int)(h*scale));
                            bitmapImage.StreamSource=stream;
                            bitmapImage.EndInit();bitmapImage.Freeze();
                            return bitmapImage;
                        }
                    });
                } finally {Slots.Release();}
                if(bitmap==null){unsupported=true;return;}
                if(dispatcher.HasShutdownStarted)return;
                preview=new WeakReference(bitmap);
                Notify("Thumbnail");Notify("ThumbVisible");GC.KeepAlive(bitmap);
            } catch(Exception){ unsupported=true; } finally {trying=false;}
        }
        internal void PreviewHash(string key) {
            if(Status==Phase.Active || Status==Phase.Complete)return;
            Old=key;Notify("OldText");Notify("HasOld");Notify("OldTip");
        }
        internal void Start() {
            Result=null;OnDisk=null;Problem=null;Status=Phase.Active;Refresh();
        }
        internal void Finish(Outcome result,string error) {
            Result=result;Problem=error;OnDisk=result==null?null:result.Destination;
            if(result!=null)Old=result.Old;
            Status=result!=null?Phase.Complete:(error==null?Phase.Pending:Phase.Failed);
            Refresh();
        }
    }
}
