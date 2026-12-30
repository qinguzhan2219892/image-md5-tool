using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Versioning;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;
using ShapePath=System.Windows.Shapes.Path;
using Label=System.Windows.Controls.TextBlock;

[assembly: AssemblyTitle("图片 MD5 批量更换")]
[assembly: AssemblyDescription("本地批量生成图片副本，核对原图和副本的 MD5")]
[assembly: AssemblyProduct("图片 MD5 批量更换")]
[assembly: AssemblyVersion("1.2.0.0")]
[assembly: AssemblyFileVersion("1.2.0.0")]
[assembly: TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName=".NET Framework 4.8")]
namespace ImageCopy {
    internal class Program {
        [STAThread]
        static void Main(string[] args) {
            AppContext.SetSwitch("Switch.System.IO.UseLegacyPathHandling",false);
            AppContext.SetSwitch("Switch.System.IO.BlockLongPaths",false);
            try{
                var app=new Application();
                var ui=new MainForm();
                ui.Window.Loaded+=delegate {if(args.Length>0)ui.Add(args);};
                app.Run(ui.Window);
            } catch(Exception e) {
                MessageBox.Show("程序无法继续运行。\n"+Files.Reason(e.GetBaseException()),"图片 MD5 批量更换",MessageBoxButton.OK,MessageBoxImage.Warning);
            }
        }
    }
    internal enum Mode {Idle, Scanning, Writing, Exporting, Pasting, Copying}
    internal sealed partial class MainForm {
        internal readonly Window Window;
        internal readonly List<Entry> Entries=new List<Entry>();
        readonly ListBox queue;
        readonly DispatcherTimer toastClock;
        readonly TaskbarItemInfo taskbar;
        internal string custom, lastInput;
        internal Mode mode=Mode.Idle;
        internal CancellationTokenSource operation,readAhead;
        internal Task pendingHash;
        bool closePending,closed;
        double fraction;
        string footerHint,copyNote;
        static Visibility Show(bool value){return value?Visibility.Visible:Visibility.Collapsed;}
        internal T C<T>(string id) where T:class {return (T)Window.FindName(id);}
        Button Btn(string id){return C<Button>(id);}
        Label Text(string id){return C<Label>(id);}
        FrameworkElement Element(string id){return C<FrameworkElement>(id);}
        void Click(string id, Action action){Btn(id).Click+=delegate{action();};}
        static object Xaml(string name) {
            using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream(name))return XamlReader.Load(stream);
        }
        internal MainForm() {
            Window=(Window)Xaml("Main.xaml");
            Window.Language=System.Windows.Markup.XmlLanguage.GetLanguage("zh-CN");
            C<ContentControl>("Logo").Content=Xaml("Logo.xaml");
            using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Picture.ico")){
                Window.Icon=BitmapFrame.Create(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);
            }
            taskbar=new TaskbarItemInfo();
            Window.TaskbarItemInfo=taskbar;
            Rect area=SystemParameters.WorkArea;
            Window.MinWidth=Math.Min(Window.MinWidth,Math.Max(650,area.Width-12));
            Window.MinHeight=Math.Min(Window.MinHeight,Math.Max(460,area.Height-12));
            Window.Width=Math.Min(Window.Width,area.Width-24);
            Window.Height=Math.Min(Window.Height,area.Height-24);
            queue=C<ListBox>("Queue");
            queue.ItemsSource=Entries;
            queue.SelectionChanged+=delegate{if(mode==Mode.Idle)UpdateCopyButton();};
            queue.AddHandler(Button.ClickEvent,new RoutedEventHandler(RowClicked));
            queue.PreviewMouseRightButtonUp+=RowRightClick;
            queue.AddHandler(ScrollViewer.ScrollChangedEvent,new ScrollChangedEventHandler(delegate{UpdateColumns();}));
            Window.SizeChanged+=delegate{UpdateColumns();};
            toastClock=new DispatcherTimer{Interval=TimeSpan.FromSeconds(2.9)};
            toastClock.Tick+=delegate{HideToast();};
            Window.StateChanged+=delegate{
                bool max=Window.WindowState==WindowState.Maximized;
                Btn("MaximizeButton").Content=max?"\ue923":"\ue922";
                Btn("MaximizeButton").ToolTip=max?"还原":"最大化";
                Element("Root").Margin=max?new Thickness(7):new Thickness(0);
            };
            Window.Closing+=OnClosing;
            Window.Closed+=delegate{closed=true;toastClock.Stop();StopReading();foreach(var entry in Entries)entry.File.Release();};
            Window.PreviewKeyDown+=OnKey;
            Window.PreviewDragOver+=OnDrag;
            Window.PreviewDragEnter+=OnDrag;
            Window.PreviewDragLeave+=delegate{Element("DragMask").Visibility=Visibility.Collapsed;};
            Window.PreviewDrop+=OnDrop;
            Click("CloseButton",Window.Close);
            Click("MinimizeButton",delegate{Window.WindowState=WindowState.Minimized;});
            Click("MaximizeButton",delegate{Window.WindowState=Window.WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized;});
            Click("HelpButton",delegate{Help(true);});
            Click("HelpOK",delegate{Help(false);});Click("HelpClose",delegate{Help(false);});
            Click("AddPictures",PickFiles); Click("MorePictures",PickFiles);
            Click("PasteImage",Paste);Click("MorePaste",Paste);Click("CopyImage",CopySelected);
            foreach(string name in new[]{"AutoPaste","AutoCopy"}) {
                C<CheckBox>(name).Checked+=delegate{PasteHint();};
                C<CheckBox>(name).Unchecked+=delegate{PasteHint();};
            }
            PasteHint();
            Click("AddDirectory",PickDir); Click("MoreDirectories",PickDir);
            Click("BrowseFolder",PickDestination);
            Click("ResetFolder",delegate{SetDestination(null);});
            Click("Clear",ClearAll);Click("Run",Run);Click("Stop",Stop);
            Click("Export",Export);Click("OpenResult",OpenResult);
            Click("LocateFailure",LocateFailure);
            Element("MeterOuter").SizeChanged+=delegate{Progress(fraction);};
            SetDestination(null);Refresh();
        }
        void UpdateColumns() {
            if(queue==null || !queue.IsVisible)return;
            Text("Tally").Text=Window.ActualWidth<862?Entries.Count.ToString("N0")+" 张":(string)Text("Tally").ToolTip;
            var scroll=queue.Template==null?null:queue.Template.FindName("PART_ScrollViewer",queue) as ScrollViewer;
            Element("Columns").Margin=new Thickness(18,0,6+((scroll!=null && scroll.ComputedVerticalScrollBarVisibility==Visibility.Visible)?SystemParameters.VerticalScrollBarWidth:0),0);
        }
        internal void Help(bool show) {
            HideToast();
            Element("HelpLayer").Visibility=Show(show);
            Element("Workspace").IsEnabled=!show;
            if(show)Btn("HelpOK").Focus();
            else if(Entries.Count==0)Btn("AddPictures").Focus();
            else queue.Focus();
        }
        bool HelpOpen {get{return Element("HelpLayer").Visibility==Visibility.Visible;}}
        void OnClosing(object sender,CancelEventArgs e) {
            if(mode==Mode.Idle)return;
            e.Cancel=true;
            if(closePending)return;
            if(mode==Mode.Exporting){closePending=true;return;}
            var answer=MessageBox.Show(Window,"停止当前任务并关闭窗口？已经保存的副本会保留。","任务正在进行",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No);
            if(answer==MessageBoxResult.Yes){
                if(mode==Mode.Idle)Window.Dispatcher.BeginInvoke(new Action(Window.Close));
                else {closePending=true;Stop();}
            }
        }
        void OnDrag(object sender,DragEventArgs e) {
            bool ok=mode==Mode.Idle && !HelpOpen && e.Data.GetDataPresent(DataFormats.FileDrop) && (e.AllowedEffects&DragDropEffects.Copy)!=0;
            e.Effects=ok?DragDropEffects.Copy:DragDropEffects.None;e.Handled=true;
            Element("DragMask").Visibility=Show(ok);
        }
        void OnDrop(object sender,DragEventArgs e) {
            Element("DragMask").Visibility=Visibility.Collapsed;e.Handled=true;
            if(mode!=Mode.Idle || HelpOpen || !e.Data.GetDataPresent(DataFormats.FileDrop))return;
            e.Effects=DragDropEffects.Copy;
            try{Add(e.Data.GetData(DataFormats.FileDrop) as string[]);}
            catch(Exception ex){Toast(Files.Reason(ex));}
        }
        void OnKey(object sender,KeyEventArgs e) {
            if(e.Key==Key.F1){Help(!HelpOpen);e.Handled=true;return;}
            if(HelpOpen){
                if(e.Key==Key.Escape){Help(false);e.Handled=true;}
                return;
            }
            if(mode!=Mode.Idle)return;
            if(e.Key==Key.Delete && queue.SelectedItems.Count>0){Remove(queue.SelectedItems.Cast<Entry>().ToList());e.Handled=true;}
            if((Keyboard.Modifiers&ModifierKeys.Control)==0)return;
            if(e.Key==Key.O){
                e.Handled=true;if((Keyboard.Modifiers&ModifierKeys.Shift)!=0)PickDir();else PickFiles();
            } else if(e.Key==Key.V || e.Key==Key.C){
                e.Handled=true;
                if(!e.IsRepeat){if(e.Key==Key.V)Paste();else CopySelected();}
            } else if(e.Key==Key.A && Entries.Count>0){queue.SelectAll();e.Handled=true;}
        }
        void HideToast(){toastClock.Stop();Element("Toast").Visibility=Visibility.Collapsed;}
        void Toast(string message) {
            if(closed || closePending)return;
            HideToast();Text("ToastText").Text=message;Element("Toast").Visibility=Visibility.Visible;
            toastClock.Interval=TimeSpan.FromSeconds(message.Length>30?5:2.7);toastClock.Start();
        }
        void PickFiles(){
            try{Add(Shell.Pictures(Window,lastInput));}catch(Exception e){Toast(Files.Reason(e));}
        }
        void PickDir(){
            try{string dir=Shell.Folder(Window,"选择要添加的图片文件夹",lastInput);if(dir!=null)Add(new[]{dir});}
            catch(Exception e){Toast(Files.Reason(e));}
        }
        void PickDestination(){
            try{
                var dir=Shell.Folder(Window,"选择保存图片副本的文件夹",custom??lastInput);
                if(!String.IsNullOrEmpty(dir))SetDestination(dir);
            }catch(Exception e){Toast(Files.Reason(e));}
        }
        internal void SetDestination(string dir) {
            custom=dir;
            var pasted=Entries.FirstOrDefault(x=>x.File.FromClipboard);
            var onlyPaste=pasted!=null && Entries.All(x=>x.File.FromClipboard);
            string folder=pasted==null?null:pasted.File.Destination(null);
            Text("Destination").Text=dir??(pasted==null?"在原图旁新建「MD5副本」文件夹":onlyPaste?folder:"文件存原图旁，粘贴图存系统「图片」下的 MD5副本");
            Text("Destination").ToolTip=dir??("文件默认保存在原图旁的 MD5副本，导入文件夹时保留子目录结构。\n粘贴的截图保存在 "+(folder??"系统图片目录下的 MD5副本")+"。");
            Btn("ResetFolder").Visibility=Show(dir!=null);
        }
        void PasteHint() {
            bool auto=C<CheckBox>("AutoPaste").IsChecked==true;
            bool copy=C<CheckBox>("AutoCopy").IsChecked==true;
            Text("PasteHint").Text=auto?(copy?"粘贴图片，自动更换 MD5 并复制":"粘贴图片，自动更换 MD5"):"拖入图片或文件夹，也可直接粘贴";
            string tip=auto?(copy?"粘贴后自动更换并复制本次图片 (Ctrl+V)":"粘贴后自动更换本次图片 (Ctrl+V)"):"粘贴到列表，等待手动处理 (Ctrl+V)";
            Btn("PasteImage").ToolTip=tip;Btn("MorePaste").ToolTip=tip;
        }
        internal async void Paste() {
            if(mode!=Mode.Idle||closed||HelpOpen)return;
            bool auto=C<CheckBox>("AutoPaste").IsChecked==true;
            Busy(Mode.Pasting);
            Message("正在粘贴图片","读取剪贴板","Clock",false);
            var token=operation.Token;
            string[] paths=null;
            Item item=null;
            Entry added=null;
            uint? stamp=null;
            try {
                var input=await ImageClipboard.Read(Window,token);
                token.ThrowIfCancellationRequested();
                if(input==null){Toast("剪贴板里没有图片，请先复制图片、截图或图片文件。");return;}
                if(auto)stamp=input.Sequence;
                if(input.Paths!=null)paths=input.Paths;
                else {
                    item=await Task.Run(()=>input.Save(token),token);
                    token.ThrowIfCancellationRequested();
                    var entry=new Entry(item);
                    Entries.Add(entry);item=null;
                    queue.Items.Refresh();footerHint=null;
                    queue.SelectedItem=entry;queue.ScrollIntoView(entry);
                    added=entry;
                }
            }catch(OperationCanceledException){Toast("已取消粘贴");}
            catch(Exception ex){Toast("粘贴失败  "+Files.Reason(ex));}
            finally{if(item!=null)item.Release();Busy(Mode.Idle,paths==null && !(added!=null && auto));}
            if(closed||closePending||token.IsCancellationRequested)return;
            if(paths!=null)Add(paths,true,stamp);
            else if(added!=null && auto)RunJobs(new[]{added},stamp);
        }
        int completedCount;
        void UpdateCopyButton() {
            bool selected=queue.SelectedItems.Count>0;
            int count=selected?queue.SelectedItems.Cast<Entry>().Count(x=>x.HasNew):completedCount;
            Btn("CopyImage").Visibility=Show(mode==Mode.Idle && completedCount>0);
            Btn("CopyImage").IsEnabled=count>0;
            Text("CopyLabel").Text=count>1?"复制 "+count.ToString("N0")+" 张":"复制图片";
            Btn("CopyImage").ToolTip=count>1?"复制"+(selected?"选中":"全部")+"的已处理图片文件 (Ctrl+C)":"复制处理后的图片，可直接粘贴 (Ctrl+C)";
        }
        void CopySelected() {
            if(mode!=Mode.Idle||closed||HelpOpen)return;
            var selected=queue.SelectedItems.Count>0?queue.SelectedItems.Cast<Entry>():Entries.AsEnumerable();
            CopyResults(selected,false,null);
        }
        internal async void CopyResults(IEnumerable<Entry> rows,bool asFiles,uint? expected) {
            if(mode!=Mode.Idle||closed||closePending)return;
            var paths=rows.Where(x=>x.HasNew).Select(x=>x.OnDisk).ToArray();
            if(paths.Length==0){Toast("请先处理图片，或选中已更换的图片再复制。");return;}
            Busy(Mode.Copying);
            var token=operation.Token;
            Message("正在复制图片",paths.Length==1?Path.GetFileName(paths[0]):paths.Length+" 张图片","Clock",false);
            try {
                using(var data=new ImageClipboard.Output()) {
                    await Task.Run(()=>data.Prepare(paths,asFiles,token),token);
                    token.ThrowIfCancellationRequested();
                    if(!await data.Publish(Window,expected,token)) {
                        Toast("剪贴板有新内容，已跳过自动复制。需要时可点「复制图片」。");return;
                    }
                    copyNote=data.HasPixels?(expected.HasValue?"已自动复制图片":"已复制图片"):"已复制 "+paths.Length+" 个图片文件";
                    copyNote+="，按 Ctrl+V 粘贴";
                    Toast(copyNote);
                }
            }catch(OperationCanceledException){Toast("已取消复制");}
            catch(Exception ex){Toast("复制失败  "+Files.Reason(ex));}
            finally{Busy(Mode.Idle);}
        }
        void StopReading(){
            var c=readAhead;readAhead=null;
            if(c!=null)c.Cancel();
        }
        void ReadQueued() {
            StopReading();
            var todo=Entries.Where(x=>x.Old==null && x.Status==Phase.Pending).ToArray();
            if(todo.Length==0 || closed || closePending)return;
            readAhead=new CancellationTokenSource();
            pendingHash=ReadQueuedAsync(todo,readAhead);
        }
        async Task ReadQueuedAsync(Entry[] todo,CancellationTokenSource cts) {
            var token=cts.Token;
            try{
                await Task.Run(delegate{
                    var buffer=new byte[256*1024];
                    var collected=new List<KeyValuePair<Entry,string>>();var clock=Stopwatch.StartNew();
                    Action push=delegate{
                        if(collected.Count==0)return;
                        token.ThrowIfCancellationRequested();
                        Window.Dispatcher.Invoke(delegate{
                            if(!token.IsCancellationRequested)
                                foreach(var p in collected)p.Key.PreviewHash(p.Value);
                        },DispatcherPriority.Background);
                        collected.Clear();clock.Restart();
                    };
                    foreach(var row in todo) {
                        token.ThrowIfCancellationRequested();
                        try{string h=Files.ReadHash(row.File.FilePath,buffer,token);collected.Add(new KeyValuePair<Entry,string>(row,h));}
                        catch(OperationCanceledException){throw;}
                        catch(Exception){} // An unreadable file is reported by the conversion, with its own row.
                        if(collected.Count>=100 || clock.ElapsedMilliseconds>=80)push();
                    }
                    push();
                },token);
            }catch(OperationCanceledException){}catch(Exception){}
            finally{if(readAhead==cts)readAhead=null;cts.Dispose();}
        }
        internal void ClearAll() {
            if(mode!=Mode.Idle)return;
            StopReading();foreach(var entry in Entries)entry.File.Release();
            Entries.Clear();queue.Items.Refresh();footerHint=null;copyNote=null;
            HideToast();Refresh();
        }
        internal void Remove(IEnumerable<Entry> selected) {
            if(mode!=Mode.Idle)return;
            var removed=new HashSet<Entry>(selected);
            foreach(var row in removed)row.File.Release();
            Entries.RemoveAll(delegate(Entry row){return removed.Contains(row);});
            queue.Items.Refresh();footerHint=null;copyNote=null;Refresh();ReadQueued();
        }
        void Busy(Mode next,bool readPending=true) {
            mode=next;
            bool idle=mode==Mode.Idle;
            foreach(var name in new[]{"Options","MorePictures","MoreDirectories","Clear","AddPictures","AddDirectory","Export","PasteImage","MorePaste"})Element(name).IsEnabled=idle;
            Btn("CopyImage").Visibility=Visibility.Collapsed;
            Btn("Run").Visibility=Show(idle);Btn("Stop").Visibility=Show(!idle && next!=Mode.Exporting);
            Btn("Stop").IsEnabled=true;
            Text("StopLabel").Text=next==Mode.Scanning?"取消导入":next==Mode.Pasting?"取消粘贴":next==Mode.Copying?"取消复制":"停止处理";
            Btn("OpenResult").Visibility=Visibility.Collapsed;
            if(!idle) {
                StopReading();HideToast();copyNote=null;
                operation=new CancellationTokenSource();
                taskbar.ProgressState=next==Mode.Writing?TaskbarItemProgressState.Normal:TaskbarItemProgressState.Indeterminate;
                Progress(0);
            } else {
                if(operation!=null)operation.Dispose();operation=null;
                Refresh();
                taskbar.ProgressState=TaskbarItemProgressState.None;
                if(closePending)Window.Dispatcher.BeginInvoke(new Action(Window.Close));
                else if(readPending)ReadQueued();
            }
        }
        internal void Stop() {
            if(operation==null || mode==Mode.Exporting)return;
            operation.Cancel();Btn("Stop").IsEnabled=false;Text("StopLabel").Text="正在停止…";
        }
        internal async void Add(string[] paths,bool pasted=false,uint? pasteStamp=null) {
            if(paths==null||paths.Length==0||mode!=Mode.Idle||closed)return;
            bool recursive=C<CheckBox>("Recursive").IsChecked==true;
            Busy(Mode.Scanning);
            var cancel=operation.Token;var existing=Entries.Select(x=>x.File.FilePath).ToArray();
            Entry[] autoJobs=null;
            Message("正在导入图片","读取所选文件和目录","Clock",false);
            try {
                var watch=Stopwatch.StartNew();
                var data=await Task.Run(()=>Files.Find(paths,pasteStamp.HasValue && !paths.Any(Directory.Exists)?new string[0]:existing,custom,recursive,cancel,delegate(int found) {
                    if(watch.ElapsedMilliseconds>100) {
                        Window.Dispatcher.Invoke(()=>Text("MessageSub").Text="已找到 "+found.ToString("N0")+" 张图片");
                        watch.Restart();
                    }
                }),cancel);
                cancel.ThrowIfCancellationRequested();
                if(data.Found.Count>0) {
                    lastInput=data.Found[0].Root;
                    var added=data.Found.Select(x=>new Entry(x)).ToArray();
                    Entries.AddRange(added);
                    queue.Items.Refresh();footerHint=null;
                    if(pasted) {
                        queue.UnselectAll();
                        if(added.Length==1)queue.SelectedItem=added[0];
                        else if(Entries.Count!=added.Length)foreach(var e in added)queue.SelectedItems.Add(e);
                        queue.ScrollIntoView(added[0]);
                        if(pasteStamp.HasValue && !data.ContainsDirectory)autoJobs=added;
                    }
                }
                var tips=new List<string>();
                if(data.Repeats>0)tips.Add("已忽略 "+data.Repeats+" 张重复图片");
                if(data.Ignored>0)tips.Add(data.Ignored+" 个文件格式不支持");
                if(data.Errors>0)tips.Add(data.Errors+" 项未能读取");
                if(tips.Count>0)Toast(String.Join("，",tips)+(data.FirstError!=null?"\n"+data.FirstError:""));
                else if(data.Found.Count==0)Toast("没有找到支持的图片，请检查文件格式或子文件夹选项。");
                else if(pasteStamp.HasValue && data.ContainsDirectory)Toast("已导入文件夹，点击「开始更换」后批量处理。");
            }catch(OperationCanceledException){Toast("已取消导入");}
            catch(Exception ex){Toast(Files.Reason(ex));}
            finally{Busy(Mode.Idle,autoJobs==null);}
            if(autoJobs!=null && !closePending && !cancel.IsCancellationRequested)RunJobs(autoJobs,pasteStamp);
        }
        void Progress(double value) {
            fraction=Math.Max(0,Math.Min(1,value));
            Element("MeterFill").Width=Math.Max(0,Element("MeterOuter").ActualWidth*fraction);
            taskbar.ProgressValue=fraction;
        }
        void Message(string title,string sub,string icon,bool meter) {
            Element("IdleNote").Visibility=Visibility.Collapsed;Element("Message").Visibility=Visibility.Visible;
            Text("MessageTitle").Text=title;Text("MessageSub").Text=sub;Text("MessageSub").ToolTip=sub;
            Element("MeterOuter").Visibility=Show(meter);
            Btn("LocateFailure").Visibility=Visibility.Collapsed;
            var glyph=C<ShapePath>("SignalPath");
            glyph.Data=(Geometry)Window.FindResource(icon);
            bool good=icon=="Check", warning=icon=="Alert";
            glyph.Stroke=new SolidColorBrush(good?Color.FromRgb(5,140,101):warning?Color.FromRgb(194,109,24):Color.FromRgb(46,96,230));
            C<Border>("Signal").Background=new SolidColorBrush(good?Color.FromRgb(229,248,241):warning?Color.FromRgb(255,244,224):Color.FromRgb(232,240,255));
        }
        internal void Refresh() {
            int n=Entries.Count;
            bool any=n!=0;
            int ok=Entries.Count(x=>x.Status==Phase.Complete),failed=Entries.Count(x=>x.Status==Phase.Failed),pending=n-ok-failed;
            bool done=any && ok==n;
            completedCount=ok;
            SetDestination(custom);UpdateCopyButton();
            Btn("CopyImage").Style=(Style)Window.FindResource(done?"Primary":"Secondary");
            Btn("Run").Style=(Style)Window.FindResource(done?"Secondary":"Primary");
            long size=Entries.Sum(x=>x.File.Size);
            Text("Tally").ToolTip=n.ToString("N0")+" 张  ·  "+Files.SizeString(size);
            Text("Tally").Text=(string)Text("Tally").ToolTip;
            Element("DropZone").Visibility=Show(!any);Element("ListPanel").Visibility=Show(any);
            Btn("Export").Visibility=Show(ok>0||failed>0);
            Btn("OpenResult").Visibility=Show(ok>0);
            Btn("Run").IsEnabled=any;
            var run=C<ShapePath>("RunIcon");
            run.Data=(Geometry)Window.FindResource(done?"Restart":"Start");
            run.Fill=done?null:Brushes.White;
            Text("RunLabel").Text=done?"再生成一批":!any?"开始更换":pending==0?"重试失败项":(ok+failed>0?"继续处理":"开始更换")+"  ("+(n-ok).ToString("N0")+")";
            Btn("Run").ToolTip=done?"从列表中的原图重新生成一批副本，现有文件会保留。":"为每张图片生成新副本并核对 MD5";
            Element("IdleNote").Visibility=Show(ok+failed==0 && footerHint==null);
            Element("Message").Visibility=Show(ok+failed>0 || footerHint!=null);
            if(done)Message("已更换 "+n.ToString("N0")+" 张图片",copyNote??(n==1?"按 Ctrl+C 复制图片":"选中图片后按 Ctrl+C 复制"),"Check",false);
            else if(ok+failed>0 || footerHint!=null){
                string summary="成功 "+ok.ToString("N0")+" 张";
                if(failed>0)summary+="   ·   失败 "+failed.ToString("N0")+" 张";
                if(pending>0)summary+="   ·   待处理 "+pending.ToString("N0")+" 张";
                string subtitle=failed>0?"列表中标明了失败原因，解决后可重试。":(footerHint??"继续处理只会生成尚未完成的副本。");
                Message(summary,copyNote??subtitle,failed>0?"Alert":"Clock",false);
                Btn("LocateFailure").Visibility=Show(failed>0);
            }
            UpdateColumns();
        }

        void LocateFailure() {
            if(mode!=Mode.Idle)return;
            int start=queue.SelectedIndex, total=Entries.Count;
            for(int step=1;step<=total;step++) {
                var row=Entries[(start+step)%total];
                if(row.Status!=Phase.Failed)continue;
                queue.SelectedItem=row;
                queue.ScrollIntoView(row);
                string reason=row.Name+"   ·   "+row.Problem;
                Text("MessageSub").Text=reason;
                Text("MessageSub").ToolTip=reason;
                return;
            }
        }
        sealed class Report {
            internal Entry Row;
            internal Outcome Result;
            internal string Problem;
        }
        internal void Run() {RunJobs(null,null);}
        async void RunJobs(Entry[] pasted,uint? pasteStamp) {
            if(mode!=Mode.Idle || Entries.Count==0 || closed || closePending)return;
            // A paste owns just its new rows, even if other imports are waiting.
            bool repeat=pasted==null && Entries.All(x=>x.Status==Phase.Complete);
            var jobs=pasted??Entries.Where(x=>repeat||x.Status!=Phase.Complete).ToArray();
            if(jobs.Length==0)return;
            uint? autoCopy=null;
            if(C<CheckBox>("AutoCopy").IsChecked==true) {
                if(pasted!=null)autoCopy=pasteStamp;
                else if(jobs.Length==1)autoCopy=ImageClipboard.GetClipboardSequenceNumber();
            }
            string folder=custom;
            footerHint=null;
            Busy(Mode.Writing);
            var token=operation.Token;
            if(repeat)foreach(var row in jobs)row.Finish(null,null);
            var finished=0;var total=jobs.Length;int failures=0;
            Message("正在更换  0 / "+total.ToString("N0"),jobs[0].Name,"Clock",true);
            Entry current=jobs[0];current.Start();
            try{
                await Task.Run(delegate{
                    var buffer=new byte[256*1024];
                    var changes=new List<Report>();
                    var watch=Stopwatch.StartNew();
                    Action<long> update=delegate(long offset) {
                        Window.Dispatcher.Invoke(delegate{
                            foreach(var job in changes)job.Row.Finish(job.Result,job.Problem);
                            if(finished<total && !token.IsCancellationRequested) {
                                if(jobs[finished]!=current){current=jobs[finished];current.Start();}
                                double fileFraction=current.File.Size<=0?0:Math.Min(0.93,offset/(double)current.File.Size*0.93);
                                Progress((finished+fileFraction)/total);
                                Text("MessageTitle").Text="正在更换  "+finished.ToString("N0")+" / "+total.ToString("N0")+"    "+Math.Floor(fraction*100)+"%";
                                Text("MessageSub").Text=current.Name+(failures>0?"   ·   失败 "+failures+" 张":"");
                                Text("MessageSub").ToolTip=current.File.FilePath;
                            }
                        },DispatcherPriority.Background);
                        changes.Clear();watch.Restart();
                    };
                    try{
                        foreach(var row in jobs) {
                            token.ThrowIfCancellationRequested();
                            var r=new Report{Row=row};
                            try{
                                r.Result=Files.WriteCopy(row.File,folder,buffer,token,delegate(long pos) {
                                    if(watch.ElapsedMilliseconds>=115)update(pos);
                                });
                            }catch(OperationCanceledException){throw;}
                            catch(Exception e){r.Problem=Files.Reason(e);failures++;}
                            changes.Add(r);finished++;
                            if(changes.Count>=96 || watch.ElapsedMilliseconds>=80)update(0);
                        }
                    }finally{if(changes.Count!=0)update(0);}
                },token);
            }catch(OperationCanceledException){footerHint="已停止，已保存的副本会保留。";}
            catch(Exception ex){Toast(Files.Reason(ex));}
            finally{
                if(current.Status==Phase.Active)current.Finish(null,null);
                if(token.IsCancellationRequested && finished<total)footerHint="已停止，已保存的副本会保留。";
                Busy(Mode.Idle,!autoCopy.HasValue || token.IsCancellationRequested || !jobs.All(x=>x.HasNew));
            }
            if(autoCopy.HasValue && !token.IsCancellationRequested && !closePending) {
                if(jobs.All(x=>x.HasNew))CopyResults(jobs,false,autoCopy);
                else Toast("有图片未能处理，已保留剪贴板原内容。");
            }
        }

        static string OutputRoot(Entry row) {
            if(!row.HasNew)return null;
            string root=Path.GetDirectoryName(row.OnDisk);
            if(!String.IsNullOrEmpty(row.File.RelativeDir)) {
                foreach(var part in row.File.RelativeDir.Split(new[]{'\\','/'},StringSplitOptions.RemoveEmptyEntries)) {
                    var parent=Directory.GetParent(root);if(parent!=null)root=parent.FullName;
                }
            }
            return root;
        }
        void OpenResult() {
            try {
                var dirs=Entries.Where(x=>x.HasNew).Select(OutputRoot).Distinct(Files.Names).ToList();
                if(dirs.Count==0)return;
                if(dirs.Count==1){Shell.View(dirs[0],false);return;}
                var menu=new ContextMenu{MaxWidth=690,MaxHeight=385};
                foreach(var folder in dirs) {
                    string name=folder;
                    MenuOption(menu,name,delegate{Shell.View(name,false);},true);
                }
                menu.PlacementTarget=Btn("OpenResult");menu.Placement=PlacementMode.Top;menu.IsOpen=true;
            }catch(Exception ex){Toast(Files.Reason(ex));}
        }
        void MenuOption(ContextMenu menu,string caption,Action action,bool enabled) {
            var item=new MenuItem{Header=new Label{Text=caption,TextTrimming=TextTrimming.CharacterEllipsis,MaxWidth=632},IsEnabled=enabled,FontSize=13,Padding=new Thickness(10,6,15,6)};
            item.Click+=delegate{try{action();}catch(Exception e){Toast(Files.Reason(e));}};
            menu.Items.Add(item);
        }
        void CopyValue(string value){
            if(String.IsNullOrEmpty(value))return;
            try{Clipboard.SetText(value);copyNote=null;if(mode==Mode.Idle)Refresh();Toast("已复制 MD5");}
            catch(Exception){Toast("剪贴板正在被占用，请稍后重试。");}
        }
        void RowMenu(Entry row,FrameworkElement anchor) {
            var menu=new ContextMenu{MinWidth=188};
            var selected=queue.SelectedItems.Cast<Entry>().ToList();
            if(!selected.Contains(row))selected=new List<Entry>{row};
            MenuOption(menu,"复制图片",delegate{CopyResults(new[]{row},false,null);},row.HasNew && mode==Mode.Idle);
            MenuOption(menu,selected.Count>1?"复制所选副本为文件":"复制为文件",delegate{CopyResults(selected,true,null);},selected.Any(x=>x.HasNew) && mode==Mode.Idle);
            menu.Items.Add(new Separator());
            if(!row.File.FromClipboard)MenuOption(menu,"定位原图",delegate{Shell.View(row.File.FilePath,true);},true);
            MenuOption(menu,"定位副本",delegate{Shell.View(row.OnDisk,true);},row.HasNew);
            menu.Items.Add(new Separator());
            MenuOption(menu,"复制原 MD5",delegate{CopyValue(row.Old);},row.HasOld);
            MenuOption(menu,"复制新 MD5",delegate{CopyValue(row.NewText);},row.HasNew);
            menu.Items.Add(new Separator());
            MenuOption(menu,selected.Count>1?"移出所选 "+selected.Count+" 项":"从列表移出",delegate{Remove(selected);},mode==Mode.Idle);
            menu.PlacementTarget=anchor;menu.Placement=anchor==null?PlacementMode.MousePoint:PlacementMode.Bottom;
            menu.IsOpen=true;
        }
        void RowClicked(object sender,RoutedEventArgs e) {
            var button=e.OriginalSource as Button;
            if(button==null)return;
            var row=button.DataContext as Entry;
            if(row==null)return;
            switch(button.Tag as string) {
                case "old":if(row.HasOld)CopyValue(row.Old);break;
                case "new":if(row.HasNew)CopyValue(row.NewText);break;
                case "copy":if(row.HasNew)CopyResults(new[]{row},false,null);break;
                case "menu":RowMenu(row,button);break;
            }
            e.Handled=true;
        }
        void RowRightClick(object sender,MouseButtonEventArgs e) {
            var item=ItemsControl.ContainerFromElement(queue,e.OriginalSource as DependencyObject) as ListBoxItem;
            if(item==null || !(item.DataContext is Entry))return;
            if(!item.IsSelected)queue.SelectedItem=item.DataContext;
            RowMenu((Entry)item.DataContext,null);e.Handled=true;
        }

        internal void WriteReport(string path) {
            if(!String.Equals(Path.GetExtension(path),".csv",StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("请使用 .csv 文件名保存记录。");
            path=Files.ForIO(path);
            string folder=Path.GetDirectoryName(path);
            string temp=Path.Combine(folder,".ic-"+Guid.NewGuid().ToString("N")+".tmp");
            bool created=false;
            try {
                using(var handle=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                    created=true;
                    using(var writer=new StreamWriter(handle,new UTF8Encoding(true))) {
                        writer.WriteLine("原图路径,副本路径,原 MD5,新 MD5,状态,错误原因");
                        foreach(var row in Entries) {
                            string[] cells={row.File.FromClipboard?"剪贴板 / "+row.Name:row.File.FilePath,row.OnDisk,row.Old,row.HasNew?row.NewText:"",row.State,row.Problem};
                            writer.WriteLine(String.Join(",",cells.Select(Files.Cell)));
                        }
                    }
                }
                if(File.Exists(path))File.Replace(temp,path,null);else File.Move(temp,path);
                created=false;
            }finally{if(created)try{File.Delete(temp);}catch{}}
        }
        async void Export() {
            if(mode!=Mode.Idle || Entries.Count==0)return;
            try {
                var done=Entries.FirstOrDefault(x=>x.HasNew);
                var path=Shell.SaveReport(Window,done==null?custom??lastInput:OutputRoot(done));
                if(String.IsNullOrEmpty(path))return;
                Busy(Mode.Exporting);
                Message("正在导出记录",Path.GetFileName(path),"Clock",false);
                try{
                    await Task.Run(()=>WriteReport(path));
                    Toast("已导出 "+Entries.Count.ToString("N0")+" 条记录");
                }finally{Busy(Mode.Idle);}
            }catch(Exception ex){Toast("导出失败  "+Files.Reason(ex));}
        }
    }
}
