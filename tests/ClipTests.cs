using System;
using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ImageCopy {
#if !TEST_SHIM
#error In-memory shim required
#endif
    using Clipboard = ImageCopy.TestClipboard;
    internal static class ClipTests {
        static Application app;
        static MainForm ui;
        static string root, destination;
        static int errors;
        const int W=317, H=171;

        [STAThread] static int Main() {
            Console.OutputEncoding=new UTF8Encoding(false);
            Console.WriteLine("In-memory clipboard fixture");
            AppContext.SetSwitch("Switch.System.IO.UseLegacyPathHandling",false);
            AppContext.SetSwitch("Switch.System.IO.BlockLongPaths",false);
            root=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"trial-"+Guid.NewGuid().ToString("N").Substring(0,10));
            destination=Path.Combine(root,"导出 副本");
            Directory.CreateDirectory(destination);
            Environment.SetEnvironmentVariable("TEMP",root);
            Environment.SetEnvironmentVariable("TMP",root);
            Environment.CurrentDirectory=root;
            Console.WriteLine("Directory "+root);
            app=new Application();
            app.DispatcherUnhandledException+=delegate(object s,DispatcherUnhandledExceptionEventArgs e) {
                Console.WriteLine("Dispatcher failure "+e.Exception);
                e.Handled=true;errors++;app.Shutdown(2);
            };
            try {
                ui=new MainForm();
                var win=ui.Window;
                win.ShowInTaskbar=false;win.ShowActivated=false;
                win.WindowStartupLocation=WindowStartupLocation.Manual;
                win.Left=-24000;win.Top=-15000;
                win.Loaded+=delegate{win.Dispatcher.InvokeAsync((Action)Run,DispatcherPriority.ApplicationIdle);};
                app.Run(win);
            } catch(Exception e) {Console.WriteLine(e);return 2;}
            return errors==0 ? 0 : 1;
        }
        static void Check(bool ok,string what) {
            if(!ok)throw new Exception(what);
            Console.WriteLine("PASS "+what);
        }
        static async Task Click(string id) {
            var b=ui.C<Button>(id);
            if(b==null || !b.IsVisible || !b.IsEnabled)throw new Exception("Unavailable button "+id);
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,b));
            await WaitForIdle(id);
        }
        static async Task WaitForIdle(string id) {
            var watch=Stopwatch.StartNew();
            do {
                if(watch.ElapsedMilliseconds>15000)throw new TimeoutException(id+" pending "+ui.mode);
                await Task.Delay(80);
            } while(ui.mode!=Mode.Idle);
            if(ui.pendingHash!=null)await ui.pendingHash;
            await Task.Delay(100);
        }
        static BitmapSource Pattern(bool alpha) {
            var bytes=new byte[4*W*H];
            for(int p=0;p<bytes.Length;p+=4) {
                bytes[p]=(byte)(p*7);bytes[p+1]=(byte)(p*5);bytes[p+2]=(byte)(255-p);
                bytes[p+3]=alpha ? (byte)(((p/4)%4)*85) : (byte)255;
            }
            var image=BitmapSource.Create(W,H,96,96,PixelFormats.Bgra32,null,bytes,W*4);
            image.Freeze();return image;
        }
        static byte[] Png(BitmapSource image) {
            var png=new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(image));
            using(var stream=new MemoryStream()){png.Save(stream);return stream.ToArray();}
        }
        static BitmapSource Read(string path) {
            using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete))
                return BitmapFrame.Create(stream,BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.OnLoad);
        }
        static byte[] Pixels(BitmapSource image,bool alpha) {
            int stride=alpha ? W*4 : W*3;
            var converted=new FormatConvertedBitmap(image,alpha ? PixelFormats.Bgra32 : PixelFormats.Bgr24,null,0);
            var pixels=new byte[stride*H];converted.CopyPixels(pixels,stride,0);return pixels;
        }
        static void Compare(BitmapSource image,BitmapSource expected,bool alpha,string title) {
            Check(image!=null && image.PixelWidth==W && image.PixelHeight==H,title+" full dimensions");
            var a=Pixels(image,alpha);var b=Pixels(expected,alpha);
            for(int i=0;i<a.Length;i++) {
                if(alpha && i%4!=3 && b[i-i%4+3]==0)continue;
                if(a[i]!=b[i])throw new Exception(title+" pixel byte "+i+" expected "+b[i]+", received "+a[i]);
            }
            Check(true,title+(alpha?" RGB + transparency":" RGB"));
        }
        static void CheckCopy(Entry row) {
            Check(row.HasNew && row.Old!=row.NewText && File.Exists(row.OnDisk) &&
                Path.GetDirectoryName(row.OnDisk)==destination,"new output and changed digest in chosen directory");
        }
        static void FileDrop(params string[] expected) {
            var paths=Clipboard.GetFileDropList().Cast<string>().ToList();
            Check(paths.Count==expected.Length && expected.All(paths.Contains),"file payload contains "+expected.Length+" exact output paths");
        }
        static async Task Screenshot() {
            Check(ui.C<CheckBox>("AutoPaste").IsChecked==true,"automatic processing defaults on");
            Check(ui.C<CheckBox>("AutoCopy").IsChecked==true,"auto-copy defaults on");
            var image=Pattern(false);
            Clipboard.SetImage(image);
            await Click("PasteImage");
            Check(ui.Entries.Count==1 && ui.Entries[0].File.FromClipboard,"paste a bitmap into empty list");
            var row=ui.Entries[0];
            string temp=row.File.FilePath;
            Compare(Read(temp),image,false,"screenshot input");
            CheckCopy(row);
            Compare(Read(row.OnDisk),image,false,"screenshot output");
            Compare(Clipboard.GetImage(),image,false,"automatic copy");
            FileDrop(row.OnDisk);
            Clipboard.SetText("manual copy test");
            await Click("CopyImage");
            Compare(Clipboard.GetImage(),image,false,"manual copy");
            FileDrop(row.OnDisk);
            await Click("Clear");
            Check(!File.Exists(temp) && File.Exists(row.OnDisk),"clear removes temporary original only");
            Compare(Clipboard.GetImage(),image,false,"clipboard after clear");
        }
        static void SetPng(BitmapSource image) {
            var data=new DataObject();
            using(var stream=new MemoryStream(Png(image))) {
                data.SetData("PNG",stream,false);
                Clipboard.SetDataObject(data,true);
            }
        }
        static async Task Transparent() {
            var image=Pattern(true);
            SetPng(image);
            await Click("PasteImage");
            Check(ui.Entries.Count==1,"paste raw PNG stream");
            var row=ui.Entries[0];
            Compare(Read(row.File.FilePath),image,true,"PNG input");
            CheckCopy(row);
            Compare(Read(row.OnDisk),image,true,"PNG output");
            FileDrop(row.OnDisk);
            var source=Clipboard.GetData("PNG") as Stream;
            Check(source!=null,"automatic copy advertises PNG");
            using(source) {
                if(source.CanSeek)source.Position=0;
                Compare(BitmapFrame.Create(source,BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.OnLoad),image,true,"copied PNG");
            }
            var firstFile=row.OnDisk;
            var firstBytes=File.ReadAllBytes(firstFile);
            Clipboard.SetImage(Pattern(false));
            await Click("MorePaste");
            Check(ui.Entries.Count==2 && ui.Entries[0].HasNew,"paste screenshot via MorePaste");
            CheckCopy(ui.Entries[1]);
            FileDrop(ui.Entries[1].OnDisk);
            Compare(Clipboard.GetImage(),Pattern(false),false,"second copy");
            SetPng(image);
            await Click("MorePaste");
            Check(ui.Entries.Count==3 && ui.Entries[2].NewText!=row.NewText,"paste same transparent PNG again creates a new digest");
            CheckCopy(ui.Entries[2]);
            FileDrop(ui.Entries[2].OnDisk);
            Check(row.OnDisk==firstFile && File.ReadAllBytes(firstFile).SequenceEqual(firstBytes),"earlier result unchanged");
            var temp=ui.Entries.Select(x=>x.File.FilePath).ToArray();
            await Click("Clear");
            Check(!temp.Any(File.Exists) && File.Exists(row.OnDisk),"all pasted originals cleaned, output retained");
        }
        static async Task FilesTest() {
            string a=Path.Combine(root,"原图 第一张.png"),b=Path.Combine(root,"画面 二号 ②.png");
            File.WriteAllBytes(a,Png(Pattern(false)));File.WriteAllBytes(b,Png(Pattern(true)));
            var paths=new StringCollection{a,b};
            Clipboard.SetFileDropList(paths);
            await Click("PasteImage");
            Check(ui.Entries.Count==2 && ui.Entries.All(e=>!e.File.FromClipboard && paths.Contains(e.File.FilePath)),"multi-file import with Unicode names");
            foreach(var row in ui.Entries)CheckCopy(row);
            FileDrop(ui.Entries.Select(x=>x.OnDisk).ToArray());
            var queue=ui.C<ListBox>("Queue");
            queue.SelectAll();
            await Click("CopyImage");
            FileDrop(ui.Entries.Select(x=>x.OnDisk).ToArray());
            queue.UnselectAll();queue.SelectedIndex=0;
            await Click("CopyImage");
            FileDrop(ui.Entries[0].OnDisk);
            Check(Clipboard.GetImage()!=null,"one selected result exposes an image");
            await Click("Clear");
            Check(File.Exists(a) && File.Exists(b),"file-drop originals retained");
        }
        static async Task LeavePending() {
            string manual=Path.Combine(root,"手动添加.png"),later=Path.Combine(root,"稍后添加.png");
            File.WriteAllBytes(manual,Png(Pattern(true)));File.WriteAllBytes(later,Png(Pattern(false)));
            ui.Add(new[]{manual});
            await WaitForIdle("Manual add");
            Check(ui.Entries.Count==1 && ui.Entries[0].Status==Phase.Pending,"manual addition stays pending");
            Entry untouched=ui.Entries[0];
            Clipboard.SetImage(Pattern(false));
            await Click("MorePaste");
            CheckCopy(ui.Entries[1]);FileDrop(ui.Entries[1].OnDisk);
            Check(untouched.Status==Phase.Pending && untouched.OnDisk==null,"bitmap paste skips unrelated manual job");
            Clipboard.SetFileDropList(new StringCollection{later});
            await Click("MorePaste");
            CheckCopy(ui.Entries[2]);FileDrop(ui.Entries[2].OnDisk);
            Compare(Clipboard.GetImage(),Pattern(false),false,"single file paste");
            Check(untouched.Status==Phase.Pending && untouched.OnDisk==null,"file paste skips unrelated manual job");
        }
        static async Task PreserveNewClipboard() {
            Clipboard.SetImage(Pattern(false));
            var pending=Click("PasteImage");
            Clipboard.SetText("copied while working");
            await pending;
            CheckCopy(ui.Entries[0]);
            Check(Clipboard.GetText()=="copied while working","bitmap paste respects newer clipboard contents");
            string file=Path.Combine(root,"后来.jpg.png");
            File.WriteAllBytes(file,Png(Pattern(true)));
            Clipboard.SetFileDropList(new StringCollection{file});
            pending=Click("MorePaste");
            Clipboard.SetText("newer copy during file import");
            await pending;
            CheckCopy(ui.Entries[1]);
            Check(Clipboard.GetText()=="newer copy during file import","file paste respects newer clipboard contents");
        }
        static async Task ManualMode() {
            ui.C<CheckBox>("AutoPaste").IsChecked=false;
            Clipboard.SetImage(Pattern(false));
            await Click("PasteImage");
            Check(ui.Entries.Count==1 && ui.Entries[0].Status==Phase.Pending,"automatic processing can be disabled");
            await Click("Run");
            CheckCopy(ui.Entries[0]);FileDrop(ui.Entries[0].OnDisk);
            Compare(Clipboard.GetImage(),Pattern(false),false,"manual single run still auto-copies");
            ui.C<CheckBox>("AutoCopy").IsChecked=false;
            SetPng(Pattern(true));
            await Click("MorePaste");
            Check(ui.Entries[1].Status==Phase.Pending,"second manual paste waits for Run");
            Clipboard.SetText("manual mode");
            await Click("Run");
            CheckCopy(ui.Entries[1]);
            Check(Clipboard.GetText()=="manual mode","manual run can opt out of auto-copy");
        }
        static async Task RepeatFile() {
            string dir=Path.Combine(root,"重复粘贴");
            Directory.CreateDirectory(dir);
            string path=Path.Combine(dir,"原图.png");
            File.WriteAllBytes(path,Png(Pattern(true)));
            ui.SetDestination(null);
            try {
                Clipboard.SetFileDropList(new StringCollection{path});
                await Click("PasteImage");
                var first=ui.Entries.Single();
                Check(first.HasNew && first.Old!=first.NewText,"single file automatically changed without Run");
                FileDrop(first.OnDisk);
                await Click("MorePaste");
                var second=ui.Entries.Last();
                Check(second.Old==first.NewText && second.NewText!=second.Old && File.Exists(first.OnDisk),"paste prior result generates a fresh file");
                Check(Path.GetDirectoryName(second.OnDisk)==Path.GetDirectoryName(first.OnDisk),"repeat does not nest output folders");
                Clipboard.SetFileDropList(new StringCollection{path});
                await Click("MorePaste");
                var third=ui.Entries.Last();
                Check(ui.Entries.Count==3 && third.HasNew && third.Old==first.Old && third.NewText!=first.NewText,"same input path can be processed again");
                FileDrop(third.OnDisk);
                ui.ClearAll();
                Clipboard.SetFileDropList(new StringCollection{dir});
                await Click("PasteImage");
                Check(ui.Entries.Count==1 && ui.Entries[0].Status==Phase.Pending,"folder waits for manual start");
                FileDrop(dir);
                ui.ClearAll();
                ui.C<CheckBox>("AutoCopy").IsChecked=false;
                Clipboard.SetFileDropList(new StringCollection{path});
                await Click("PasteImage");
                Check(ui.Entries.Single().HasNew,"independent auto-processing switch");
                FileDrop(path);
                ui.ClearAll();
                ui.C<CheckBox>("AutoCopy").IsChecked=true;
                var broken=Path.Combine(dir,"损坏.png");
                File.WriteAllBytes(broken,new byte[0]);
                Clipboard.SetFileDropList(new StringCollection{path,broken});
                await Click("PasteImage");
                Check(ui.Entries.Any(x=>x.HasNew) && ui.Entries.Any(x=>x.Status==Phase.Failed),"partial failure");
                FileDrop(path,broken);
            }finally{ui.SetDestination(destination);}
        }
        static async Task TextOnly() {
            Clipboard.SetText("plain text");
            await Click("PasteImage");
            Check(ui.Entries.Count==0 && Clipboard.GetText()=="plain text","text is ignored and retained");
        }
        static async void Run() {
            try {
                ui.SetDestination(destination);
                foreach(var test in new Func<Task>[]{Screenshot,Transparent,FilesTest,LeavePending,PreserveNewClipboard,ManualMode,RepeatFile,TextOnly}) {
                    Console.WriteLine("TEST "+test.Method.Name);
                    try {await test();}
                    catch(Exception e) {
                        errors++;
                        Console.WriteLine("FAIL "+e+"\nUI "+ui.C<TextBlock>("ToastText").Text);
                    }
                    if(ui.mode!=Mode.Idle)break;
                    ui.ClearAll();ui.C<CheckBox>("AutoCopy").IsChecked=true;
                    ui.C<CheckBox>("AutoPaste").IsChecked=true;
                    await Task.Delay(60);
                }
                Console.WriteLine("Tests completed with "+errors+" failure(s)");
            } catch(Exception e){errors++;Console.WriteLine("FAIL "+e);}
            finally {app.Shutdown(errors==0?0:1);}
        }
    }
}
