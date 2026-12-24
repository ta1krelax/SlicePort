using System;
using System.IO;
using System.Reflection;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Markup;
using System.Windows.Threading;
using Microsoft.Win32;

[assembly: AssemblyTitle("SlicePort · Xradia 转 TIFF")]
[assembly: AssemblyVersion("1.1.1.0")]
[assembly: AssemblyProduct("SlicePort")]
namespace XradiaTiff {
    static class Program {
        [STAThread] public static void Main(string[] args) {
            try{
                var app=new Application();
                var view=new MainView(args);
                app.Run(view.Win);
            }catch(Exception ex){
                MessageBox.Show(ex.GetBaseException().Message,"SlicePort · 出错了",MessageBoxButton.OK,MessageBoxImage.Error);
            }
        }
    }
    sealed partial class MainView {
        public readonly Window Win;
        readonly DispatcherTimer tick=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(200)};
        readonly DispatcherTimer scrubTick=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(180)};
        readonly Stopwatch watch=new Stopwatch();
        readonly Stopwatch ramTick=new Stopwatch();
        CancellationTokenSource loading,preview;
        bool changing,closeWhenDone;
        string lastFolder;
        Volume source;
        Job job;
        double fraction;
        T Find<T>(string name) where T:class {return Win.FindName(name) as T;}
        TextBlock Text(string name){return Find<TextBlock>(name);}
        TextBox Box(string name){return Find<TextBox>(name);}
        Button Btn(string name){return Find<Button>(name);}
        Slider Scrub {get{return Find<Slider>("Scrub");}}
        bool Stack {get{return Find<RadioButton>("Stack").IsChecked==true;}}
        static Visibility Show(bool on){return on?Visibility.Visible:Visibility.Collapsed;}
        public MainView(string[] paths) {
            using(var s=Assembly.GetExecutingAssembly().GetManifestResourceStream("Main.xaml"))Win=(Window)XamlReader.Load(s);
            Win.Height=Math.Min(Win.Height,Math.Max(Win.MinHeight,SystemParameters.WorkArea.Height-12));
            Win.Width=Math.Min(Win.Width,Math.Max(Win.MinWidth,SystemParameters.WorkArea.Width-16));
            var shell=Find<Grid>("Shell");
            var body=Find<ScrollViewer>("Body");
            var cards=Find<Grid>("Cards");
            resize=delegate{
                bool compact=shell.ActualHeight<(batch==null?638:686);
                shell.RowDefinitions[0].Height=new GridLength(compact?57:78);
                shell.RowDefinitions[2].Height=new GridLength((compact?128:164)+(batch==null?0:48));
                Find<Border>("Footer").Padding=compact?new Thickness(20,7,20,7):new Thickness(22,14,22,14);
                Find<Border>("Footer").Margin=new Thickness(24,0,24,compact?9:20);
                Find<Border>("ConfigCard").Padding=compact?new Thickness(20,11,20,11):new Thickness(22,18,22,18);
                cards.Margin=compact?new Thickness(24,10,24,10):new Thickness(24,18,24,14);
                cards.MinHeight=compact?337:356;
            };
            shell.SizeChanged+=delegate{resize();};
            body.SizeChanged+=delegate{
                cards.Height=Math.Max(cards.MinHeight,body.ActualHeight-cards.Margin.Top-cards.Margin.Bottom);
            };
            Btn("Choose").Click+=delegate{SelectFile();};
            WireBatch();
            Box("Input").PreviewMouseLeftButtonDown+=(s,e)=>{e.Handled=true;SelectFile();};
            Btn("Browse").Click+=delegate{
                try {
                    string dir=Picker.Folder(Win,Box("Output").Text);
                    if(dir!=null)Box("Output").Text=dir;
                }catch(Exception e){MessageBox.Show(Win,"无法打开文件夹选择器，可直接粘贴路径。\n"+e.Message,"SlicePort");}
            };
            Btn("Open").Click+=delegate{
                try{if(Directory.Exists(lastFolder))Process.Start(new ProcessStartInfo("explorer.exe","\""+lastFolder+"\""){UseShellExecute=true});
                    else MessageBox.Show(Win,"找不到输出目录。","SlicePort");}
                catch(Exception e){MessageBox.Show(Win,e.Message,"SlicePort");}
            };
            Btn("Reset").Click+=delegate{
                if(source==null)return;
                Box("First").Text="1";Box("Last").Text=source.Count.ToString();
            };
            Box("First").TextChanged+=delegate{Refresh();};
            Box("Last").TextChanged+=delegate{Refresh();};
            Box("Output").TextChanged+=delegate{
                Text("OutTip").Visibility=Show(Box("Output").Text.Length==0);
                Box("Output").ToolTip=Box("Output").Text;
                Refresh();
            };
            Find<RadioButton>("Sequence").Checked+=delegate{Refresh();};
            Find<RadioButton>("Stack").Checked+=delegate{Refresh();};
            Btn("Go").Click+=delegate{
                if(batch!=null){BatchButton();return;}
                if(job==null)RunJob();
                else if(!job.Cancelled) {
                    job.Pause(!job.Paused);
                    if(job.Paused)watch.Stop();else watch.Start();
                    Update();
                }
            };
            Btn("Cancel").Click+=delegate{
                if(batch!=null&&loading!=null)loading.Cancel();
                else if(busy)CancelBatch(false);
                else RequestCancel(false);
            };
            Find<Border>("Track").SizeChanged+=delegate{Progress(fraction);};
            Win.PreviewDragOver+=(s,e)=>{
                e.Effects=!busy&&job==null&&e.Data.GetDataPresent(DataFormats.FileDrop)?DragDropEffects.Copy:DragDropEffects.None;
                e.Handled=true;
            };
            Win.PreviewDrop+=(s,e)=>{
                e.Handled=true;
                if(busy||job!=null||!e.Data.GetDataPresent(DataFormats.FileDrop))return;
                string[] files=e.Data.GetData(DataFormats.FileDrop) as string[];
                if(files==null||files.Length==0)return;
                if(Box("Output").IsMouseOver&&files.Length==1&&Directory.Exists(files[0]))
                    Box("Output").Text=files[0];
                else LoadPaths(files);
            };
            Scrub.ValueChanged+=delegate{
                if(changing||source==null||job!=null)return;
                if(preview!=null)preview.Cancel();
                Text("Index").Text=Position((int)Math.Round(Scrub.Value))+"  …";
                scrubTick.Stop();scrubTick.Start();
            };
            scrubTick.Tick+=delegate{scrubTick.Stop();PreviewAt();};
            tick.Tick+=delegate{Update();};
            Win.Loaded+=delegate{
                Update();tick.Start();
                if(paths!=null&&paths.Length>0)LoadPaths(paths);
            };
            Win.Closing+=(s,e)=>{
                if(busy){e.Cancel=true;CancelBatch(true);}
                else if(job!=null) {e.Cancel=true;RequestCancel(true);}
                else {tick.Stop();scrubTick.Stop();if(loading!=null)loading.Cancel();if(preview!=null)preview.Cancel();}
            };
        }
        void SelectFile() {
            if(busy||job!=null)return;
            var d=new OpenFileDialog{
                Filter="Xradia 文件 (*.txm;*.txrm;*.xrm)|*.txm;*.txrm;*.xrm|重构切片 (*.txm)|*.txm|投影序列 (*.txrm)|*.txrm|单幅图像 (*.xrm)|*.xrm",
                Title="选择 Xradia 文件（按 Ctrl 或 Shift 多选）",CheckFileExists=true,Multiselect=true
            };
            if(source!=null)d.InitialDirectory=Path.GetDirectoryName(source.PathName);
            if(d.ShowDialog(Win)==true)LoadPaths(d.FileNames);
        }
        void Status(string s,bool warning) {
            Text("Status").Text=s;Text("Status").ToolTip=s;
            Text("Status").Foreground=warning?Brushes.SaddleBrown:Win.Foreground;
        }
        void Detail(string s){Text("Details").Text=s;Text("Details").ToolTip=s;}
        void Progress(double x) {
            fraction=Math.Min(1,Math.Max(0,x));
            Find<Border>("Fill").Width=fraction*Find<Border>("Track").ActualWidth;
            Text("Percent").Text=fraction==0?"0%":fraction>=1?"100%":Math.Min(99.9,fraction*100).ToString("0.0")+"%";
        }
        void ClearStats() {
            Progress(0);
            Text("Stats").Text="已完成  —      速度  —      剩余时间  —";
            Btn("Open").Visibility=Visibility.Collapsed;
        }
        // Set the default before loading. A later manual edit belongs to this selection.
        void SetOutputFromInput(string first,bool directory) {
            string path=Path.GetFullPath(first);
            var output=Box("Output");
            output.Text=directory?path:Path.GetDirectoryName(path);
            output.CaretIndex=output.Text.Length;
            Win.Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(delegate{
                if(!output.IsKeyboardFocusWithin)output.ScrollToHorizontalOffset(Double.MaxValue);
                if(inputs==null||inputs.Length==1)Box("Input").ScrollToHorizontalOffset(Double.MaxValue);
            }));
        }
        public async void Load(string file) {
            if(busy||job!=null)return;
            SwitchMode(null);
            inputs=null;
            if(loading!=null)loading.Cancel();
            if(preview!=null)preview.Cancel();
            scrubTick.Stop();
            var c=new CancellationTokenSource();loading=c;
            var token=c.Token;
            Volume v=null;Thumb t=null;
            changing=true;source=null;
            ClearStats();
            Status("正在读取文件信息和预览…",false);Detail("仅以只读方式打开源文件。");
            Box("Input").Text=file; Box("Input").ToolTip=file; Box("Input").CaretIndex=file.Length;
            Box("Input").ScrollToEnd();
            Text("InputTip").Visibility=Visibility.Collapsed;
            Btn("Go").IsEnabled=false;
            Find<Grid>("Range").IsEnabled=false;
            Box("First").Text=Box("Last").Text="";
            Text("Pitch").Text=Text("Dims").Text=Text("Dtype").Text="—";
            Text("SourceHint").Text="正在读取";
            Text("Estimate").Text="—";
            Text("Index").Text="—";
            Text("PreviewHint").Text="正在载入…";
            Find<Image>("Preview").Source=null; Find<StackPanel>("Empty").Visibility=Visibility.Visible;
            Scrub.IsEnabled=false;changing=false;
            try {
                SetOutputFromInput(file,false);
                await Task.Run(()=>{
                    token.ThrowIfCancellationRequested();
                    using(var doc=new Doc(file)) {
                        v=Volume.Read(doc,file);
                        t=Thumb.Load(doc,v,(v.Count+1)/2,token);
                    }
                },token);
                if(token.IsCancellationRequested)return;
                changing=true;source=v;
                Text("SourceHint").Text=v.Kind+"  ·  "+v.Count+" "+v.Unit+"  ·  "+Hardware.Size(v.Length);
                Text("Pitch").Text=v.PixelText;
                Text("Dims").Text=v.Width+" × "+v.Height;
                Text("Dtype").Text=v.Dtype;
                Box("First").Text="1";Box("Last").Text=v.Count.ToString();
                Find<Grid>("Range").IsEnabled=v.Count>1;
                Scrub.Maximum=v.Count;Scrub.Value=(v.Count+1)/2;Scrub.IsEnabled=v.Count>1;
                Display(t);changing=false;
                Refresh();
            }catch(Exception e){
                if(token.IsCancellationRequested)return;
                source=null;changing=false;
                Text("SourceHint").Text="读取失败";Text("PreviewHint").Text="无法预览";
                Status("读取失败，请重新选择文件",true);Detail(e.Message);
            }finally{if(loading==c)loading=null;c.Dispose();}
        }
        string Position(int i){return "第 "+i+" / "+source.Count+" "+source.Unit;}
        void Display(Thumb t) {
            Text("Index").Text=Position((int)Math.Round(Scrub.Value));
            Find<StackPanel>("Empty").Visibility=Show(t==null);
            if(t==null) {
                Find<Image>("Preview").Source=null;
                Text("PreviewHint").Text="可用内存较低，暂不预览";return;
            }
            var bmp=BitmapSource.Create(t.W,t.H,96,96,PixelFormats.Gray8,null,t.Gray,t.W);
            bmp.Freeze();Find<Image>("Preview").Source=bmp;
        }
        async void PreviewAt() {
            if(source==null||job!=null)return;
            var v=source;int index=(int)Math.Round(Scrub.Value);
            var c=new CancellationTokenSource();preview=c;
            var token=c.Token;
            try {
                Thumb t=await Task.Run(()=>{
                    using(var doc=new Doc(v.PathName)) {v.Recheck(doc);return Thumb.Load(doc,v,index,token);}
                },token);
                if(!token.IsCancellationRequested)Display(t);
            }catch(Exception e){
                if(!token.IsCancellationRequested){
                    Text("Index").Text=Position(index);
                    Find<Image>("Preview").Source=null; Find<StackPanel>("Empty").Visibility=Visibility.Visible;
                    Text("PreviewHint").Text="当前图像无法读取";Detail(e.Message);
                }
            }finally{if(preview==c)preview=null;c.Dispose();}
        }
        Tiff Layout() {
            int a,b;
            if(source==null||!int.TryParse(Box("First").Text,out a)||!int.TryParse(Box("Last").Text,out b)||
                a<1||b<a||b>source.Count)return null;
            return new Tiff(source,a,b,Stack);
        }
        void Refresh() {
            if(changing||busy||job!=null)return;
            if(batch!=null){RefreshBatch();return;}
            Text("FormatTip").Text=Stack?"单个 Stack.tif，超过 4 GiB 时自动使用 BigTIFF。":"每张图像保存为一个 .tif，按源文件编号排列。";
            if(source==null)return;
            var plan=Layout();
            ClearStats();
            Btn("Go").IsEnabled=plan!=null&&!String.IsNullOrWhiteSpace(Box("Output").Text);
            Btn("Go").Content="开始转换";
            Text("Estimate").Text=plan==null?"范围无效":plan.Count+" "+source.Unit+"  ·  约 "+Hardware.Size(plan.Size);
            if(plan==null) {
                Status("请填写 1 到 "+source.Count+" 之间的有效范围",true);
                Detail("起始编号不能大于结束编号，导出包含两端。");return;
            }
            if(plan.Big)Text("FormatTip").Text="将生成 BigTIFF，请确认目标软件支持此格式。";
            if(!Btn("Go").IsEnabled){Status("请选择输出文件夹",true);Detail("");return;}
            bool raw=source.Ext==".txrm";
            Status(raw?"已就绪  ·  将导出原始投影，不执行三维重构":"已就绪  ·  "+source.Kind+"  →  "+plan.Format,raw);
            Detail("将新建 "+Path.GetFileNameWithoutExtension(source.PathName)+(raw?"_Projections":"")+"_TIFF 文件夹，同名时自动加序号。");
        }
        void RequestCancel(bool closing) {
            var j=job;if(j==null)return;
            if(!j.Cancelled) {
                string explain=j.Plan.Stack?"取消会删除尚未完成的多页文件。":"已经写完的 TIFF 会保留，可按剩余编号继续导出。";
                if(MessageBox.Show(Win,explain+"\n\n确定取消转换"+(closing?"并退出":"")+"吗？","SlicePort",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            }
            if(job!=j){if(closing)Win.Dispatcher.BeginInvoke(new Action(Win.Close));return;}
            closeWhenDone=closing;
            j.Cancel();Update();
        }
        static string Duration(double seconds){
            var t=TimeSpan.FromSeconds(Math.Min(31536000,Math.Max(0,seconds)));
            return t.TotalHours>=1?((int)t.TotalHours).ToString()+t.ToString(@"\:mm\:ss"):t.ToString(@"mm\:ss");
        }
        void Update() {
            if(!ramTick.IsRunning||ramTick.ElapsedMilliseconds>=900) {
                ramTick.Restart();
                var h=Hardware.Get();
                Text("Machine").Text=Environment.ProcessorCount+" 个逻辑处理器    ·    可用内存 "+(h.Free/1073741824.0).ToString("0.0")+" / "+(h.Total/1073741824.0).ToString("0.0")+" GiB";
                Text("AppRam").Text="系统内存占用 "+h.Load+"%    ·    本程序 "+Hardware.Size(Environment.WorkingSet);
            }
            if(busy){UpdateBatch();return;}
            var j=job;
            if(j==null)return;
            Btn("Go").Content=j.Paused?"继续转换":"暂停转换";
            Btn("Go").IsEnabled=Btn("Cancel").IsEnabled=!j.Cancelled;
            if(j.Cancelled)Status("正在停止并清理临时文件…",false);
            else if(j.Paused)Status("已暂停",false);
            else if(j.MemoryWait)Status("可用内存较低，已停止预读，内存恢复后自动继续",true);
            else if(!j.Writing)Status("正在检查输入和磁盘空间…",false);
            else if(j.Done==0&&Interlocked.Read(ref j.BytesWritten)==0)Status("正在读取第 "+j.Plan.First+" "+j.Source.Unit+"，等待磁盘响应…",false);
            else Status("正在导出"+j.Source.Kind+"  ·  "+j.Plan.Format,false);
            int done=j.Done;
            long bytes=Interlocked.Read(ref j.BytesWritten);
            double elapsed=watch.Elapsed.TotalSeconds;
            double speed=elapsed>0.1?bytes/elapsed:0;
            double remaining=(double)j.Plan.Count*j.Source.Bytes-bytes;
            Progress(Math.Min(0.999,bytes/((double)j.Plan.Count*j.Source.Bytes)));
            Text("Stats").Text=String.Format("已写入  {0} / {1} {2}      平均  {3}      剩余  {4}",
                done,j.Plan.Count,j.Source.Unit,speed>0?Hardware.Size((long)speed)+"/s":"—",
                speed>0&&!j.MemoryWait&&!j.Paused?Duration(Math.Ceiling(remaining/speed)):"—");
            Detail("已用时 "+Duration(elapsed)+"    ·    读写缓冲上限 "+j.BufferText+"    ·    "+(j.Folder??"准备输出目录"));
        }
        async void RunJob() {
            var plan=Layout();
            if(plan==null||job!=null)return;
            try{job=new Job(source,plan,Box("Output").Text);}
            catch(Exception e){Status("请检查输出位置",true);Detail(e.Message);return;}
            if(preview!=null)preview.Cancel();
            scrubTick.Stop();
            Find<Grid>("Settings").IsEnabled=false;Scrub.IsEnabled=false;
            ClearStats();Btn("Cancel").Visibility=Visibility.Visible;
            watch.Restart();Update();
            var j=job;
            bool success=false;
            try {
                await Task.Run(()=>j.Run());
                watch.Stop();
                success=true;Progress(1);
                Status("转换完成  ·  "+plan.Format,false);
                Text("Stats").Text="已保存 "+plan.Count+" "+source.Unit+"    ·    用时 "+watch.Elapsed.TotalSeconds.ToString("0.0")+" 秒    ·    平均 "+Hardware.Size((long)(plan.Size/Math.Max(0.01,watch.Elapsed.TotalSeconds)))+"/s";
                Detail(j.Folder);
            }catch(Exception e) {
                int saved=plan.Stack&&j.Done<plan.Count?0:j.Done;
                Progress((double)saved/plan.Count);
                bool cancelled=e is OperationCanceledException;
                Status(cancelled?"转换已取消":"转换未完成",!cancelled);
                Text("Stats").Text="已保存 "+saved+" / "+plan.Count+" "+source.Unit+
                    (saved>0&&saved<plan.Count?"    ·    下次可从第 "+(plan.First+saved)+" "+source.Unit+" 开始":"");
                Detail(cancelled?(plan.Stack&&saved==0?"已停止写入，多页文件未生成。":j.Folder??"已停止。"):e.Message);
            }finally{
                watch.Stop();lastFolder=j.Folder;
                Btn("Open").Visibility=Show(lastFolder!=null);
                Btn("Cancel").Visibility=Visibility.Collapsed;
                Find<Grid>("Settings").IsEnabled=true;Scrub.IsEnabled=source.Count>1;
                Btn("Go").IsEnabled=true;Btn("Go").Content=success?"再次转换":"开始转换";
                job=null;j.Dispose();
                if(closeWhenDone)Win.Close();
                else if(Text("Index").Text.EndsWith("…")) PreviewAt();
            }
        }
    }
}
