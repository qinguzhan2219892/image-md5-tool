using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ImageCopy {
 internal class InterfaceCheck {
    static int error;
    static Application app;
    static MainForm ui;
    static string dir;
    [STAThread] static int Main(){
        Console.OutputEncoding=new UTF8Encoding(false);
        AppContext.SetSwitch("Switch.System.IO.UseLegacyPathHandling",false);
        AppContext.SetSwitch("Switch.System.IO.BlockLongPaths",false);
        dir=Path.GetFullPath("ui-"+Guid.NewGuid().ToString("N").Substring(0,7));
        Directory.CreateDirectory(dir);
        File.WriteAllText("last-ui.txt",dir,new UTF8Encoding(false));
        app=new Application();
        app.DispatcherUnhandledException+=delegate(object sender, DispatcherUnhandledExceptionEventArgs e){
            Console.WriteLine("Dispatcher error "+e.Exception);e.Handled=true;error=2;app.Shutdown(2);
        };
        try{
            ui=new MainForm();
            var window=ui.Window;
            window.ShowInTaskbar=false;window.ShowActivated=false;
            window.WindowStartupLocation=WindowStartupLocation.Manual;
            window.Left=-24740;window.Top=-12440;
            window.Loaded+=delegate{window.Dispatcher.InvokeAsync((Action)RunTests,DispatcherPriority.ApplicationIdle);};
            app.Run(window);
        }catch(Exception e){Console.WriteLine(e);return 1;}
        return error;
    }
    static void Assert(bool condition,string what) {
        if(!condition)throw new Exception(what);Console.WriteLine("PASS "+what);
    }
    static void Click(string id) {
        var button=ui.C<Button>(id);
        if(!button.IsEnabled||!button.IsVisible)throw new Exception(id+" inaccessible");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button));
    }
    static async Task Ready(int ms) {
        var watch=Stopwatch.StartNew();
        while(ui.mode!=Mode.Idle) {
            if(watch.ElapsedMilliseconds>ms)throw new TimeoutException("not idle, mode "+ui.mode);
            await Task.Delay(30);
        }
        await Task.Delay(100);
    }
    static async Task Capture(string file) {
        await Task.Delay(220);
        var v=ui.C<Border>("Root");
        v.UpdateLayout();
        int width=(int)v.ActualWidth,height=(int)v.ActualHeight;
        DrawingVisual scene=new DrawingVisual();
        using(var draw=scene.RenderOpen()) {
            draw.DrawRectangle(ui.Window.Background,null,new Rect(0,0,width,height));
            draw.DrawRectangle(new VisualBrush(v){Stretch=Stretch.None,AlignmentX=AlignmentX.Left,AlignmentY=AlignmentY.Top},null,new Rect(0,0,width,height));
        }
        var bmp=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
        bmp.Render(scene);var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bmp));
        using(var fs=File.Create(Path.Combine(dir,file+".png")))png.Save(fs);
        Console.WriteLine(file+" "+width+" x "+height);
    }
    static async void RunTests() {
      try {
        string root=File.ReadAllText("latest.txt").Trim();
        string orig=Path.Combine(root,"原图与 空格");
        string stress=File.ReadAllText("stress.txt").Trim();
        var snapshots=Environment.GetEnvironmentVariable("TEST_CAPTURE")!="0";
        if(snapshots)await Capture("home");
        Click("HelpButton");Assert(ui.C<Border>("HelpLayer").IsVisible,"Help display");Click("HelpOK");
        Assert(!ui.C<Button>("Run").IsEnabled,"No empty execution");
        string outDir=Path.Combine(dir,"图片副本");
        ui.SetDestination(outDir);
        ui.C<CheckBox>("Recursive").IsChecked=false;
        ui.Add(new[]{orig});
        await Ready(12000);
        Assert(ui.Entries.Count==30,"Non-recursive add");
        Click("Clear");
        ui.C<CheckBox>("Recursive").IsChecked=true;
        ui.Add(new[]{orig});
        await Ready(12000);
        if(ui.pendingHash!=null)await ui.pendingHash;
        Assert(ui.Entries.Count==33 && ui.Entries.All(x=>x.HasOld),"Add 33 photos with MD5 previews");
        if(snapshots)await Capture("ready");
        Click("Run");await Ready(30000);
        Assert(ui.Entries.All(x=>x.HasNew && x.Old!=x.NewText && File.Exists(x.OnDisk)),"All rows changed and verified");
        if(snapshots)await Capture("finished");
        ui.Window.Width=790;ui.Window.Height=536;
        if(snapshots)await Capture("compact");
        Click("HelpButton");if(snapshots)await Capture("help");Click("HelpClose");
        ui.Window.Width=978;ui.Window.Height=676;
        string report=Path.Combine(dir,"记录.csv");
        ui.WriteReport(report);ui.WriteReport(report);
        Assert(File.ReadAllLines(report).Length==34,"CSV exported with header and 33 rows");
        var old=ui.Entries.Select(x=>x.OnDisk).ToList();
        Click("Run");await Ready(30000);
        Assert(ui.Entries.All(x=>x.HasNew && !old.Contains(x.OnDisk)) && old.All(File.Exists),"Re-run keeps first batch");
        ui.Remove(new[]{ui.Entries[1],ui.Entries[4]});Assert(ui.Entries.Count==31,"Remove two rows");
        Click("Clear");
        ui.Add(new[]{Path.Combine(stress,"mixed")});await Ready(8000);
        Click("Run");await Ready(20000);
        Assert(ui.Entries.Any(x=>x.HasNew) && ui.Entries.Count(x=>x.Status==Phase.Failed)==10,"Good and bad inputs handled separately");
        Click("LocateFailure");
        var failedList=ui.C<ListBox>("Queue");
        int firstError=failedList.SelectedIndex;
        Click("LocateFailure");
        Assert(firstError>=0 && firstError!=failedList.SelectedIndex && ((Entry)failedList.SelectedItem).Status==Phase.Failed,"Locate next failure");
        if(snapshots)await Capture("errors");
        Click("Clear");
        ui.Add(new[]{Path.Combine(stress,"many")});await Ready(10000);
        Click("Run");await Task.Delay(260);
        if(snapshots)await Capture("progress");
        if(ui.mode==Mode.Writing)Click("Stop");
        await Ready(24000);
        int n=ui.Entries.Count(x=>x.HasNew);
        Assert(n>0 && n<1000 && !ui.Entries.Any(x=>x.Status==Phase.Active),"Stopped after "+n+" files");
        Click("Run");await Ready(60000);
        Assert(ui.Entries.Count==1000 && ui.Entries.All(x=>x.HasNew) && ui.Entries.Select(x=>x.NewText).Distinct().Count()==1000,"Resumed through 1,000 files");
        if(snapshots)await Capture("thousand");
        Click("Clear");Click("ResetFolder");
        Assert(ui.Entries.Count==0 && ui.custom==null,"Clear / reset defaults");
        Console.WriteLine("All GUI tests passed. "+dir);
      }catch(Exception e){Console.WriteLine(e);error=1;}
      finally{app.Shutdown(error);}
    }
 }
}
