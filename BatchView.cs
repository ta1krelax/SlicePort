using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace XradiaTiff {
    sealed partial class MainView {
        Action resize;
        Batch batch;
        string[] inputs;
        bool busy,paused,stopBatch,reporting;
        long settled,written;
        int succeeded,failed;
        double overall;
        QueueItem current;
        ListBox Queue {get{return Find<ListBox>("Queue");}}

        void WireBatch() {
            Btn("ChooseFolder").Click+=delegate {
                try {
                    string path=Picker.Folder(Win,Box("Output").Text,true);
                    if(path!=null)LoadPaths(new[]{path});
                } catch(Exception e){MessageBox.Show(Win,e.Message,"SlicePort");}
            };
            Find<Border>("AllTrack").SizeChanged+=delegate{Overall(overall);};
            RoutedEventHandler scanAgain=delegate{
                if(!busy&&batch!=null&&inputs!=null)ScanBatch(inputs,false);
            };
            Find<CheckBox>("Recursive").Checked+=scanAgain;
            Find<CheckBox>("Recursive").Unchecked+=scanAgain;
        }
        void SwitchMode(Batch group) {
            batch=group;
            bool multi=group!=null;
            Queue.ItemsSource=null;
            Find<Border>("QueueCard").Visibility=Show(multi);
            Find<Border>("PreviewCard").Visibility=Show(!multi);
            Find<Grid>("Range").Visibility=Show(!multi);
            Find<Border>("BatchRange").Visibility=Show(multi);
            Find<StackPanel>("Overall").Visibility=Show(multi);
            Btn("Cancel").Visibility=Visibility.Collapsed;
            Btn("Go").Content=multi?"开始批量转换":"开始转换";
            Btn("Go").IsEnabled=false;
            resize();
        }
        void Overall(double value) {
            overall=Math.Max(0,Math.Min(1,value));
            Find<Border>("AllFill").Width=overall*Find<Border>("AllTrack").ActualWidth;
            Text("AllPercent").Text=overall==0?"0%":overall>=1?"100%":Math.Min(99.9,100*overall).ToString("0.0")+"%";
        }
        public void LoadPaths(string[] paths) {
            if(busy||job!=null||paths==null||paths.Length==0)return;
            if(paths.Length==1&&!Directory.Exists(paths[0])){Load(paths[0]);return;}
            ScanBatch(paths,true);
        }
        async void ScanBatch(string[] paths,bool resetOutput) {
            if(loading!=null)loading.Cancel();
            if(preview!=null)preview.Cancel();
            scrubTick.Stop();source=null;
            var c=new CancellationTokenSource();loading=c;
            var token=c.Token;
            var group=new Batch();
            SwitchMode(group);inputs=paths;
            bool recurse=Find<CheckBox>("Recursive").IsChecked==true;
            Find<Image>("Preview").Source=null;
            ClearStats();Overall(0);
            Text("AllLabel").Text="整体进度  ·  正在建立队列";
            Text("InputTip").Visibility=Visibility.Collapsed;
            Text("SourceHint").Text="批量选择";
            Box("Input").Text=paths.Length==1?paths[0]:paths.Length+" 项  ·  "+Path.GetFileName(paths[0])+" 等";
            Box("Input").ToolTip=String.Join("\n",paths.Take(15));
            Text("QueueCount").Text="正在扫描…";Text("Estimate").Text="正在计算…";
            Btn("Cancel").Visibility=Visibility.Visible;Btn("Cancel").IsEnabled=true;
            Status("正在查找 TXM 文件…",false);
            Detail("文件夹中仅加载 .txm 文件，按路径排序并去重。");
            try {
                if(resetOutput)SetOutputFromInput(paths[0],paths.Length==1||Directory.Exists(paths[0]));
                await Task.Run(()=>group.Scan(paths,recurse,token,s=>
                    Win.Dispatcher.BeginInvoke(new Action(delegate{
                        if(loading==c&&!token.IsCancellationRequested)Status(s,false);
                    }))),token);
                token.ThrowIfCancellationRequested();
                if(loading!=c)return;
                changing=true;
                Queue.ItemsSource=group.Items;
                group.Ready=true;changing=false;
                RefreshBatch();
            }catch(Exception ex){
                if(loading!=c)return;
                changing=false;group.Ready=false;
                bool canceled=ex is OperationCanceledException;
                Text("QueueCount").Text=Text("Estimate").Text="—";
                Text("AllLabel").Text="整体进度  ·  未开始";
                Status(canceled?"扫描已取消":"读取队列失败",!canceled);
                Detail(canceled?"可重新选择输入文件或文件夹。":ex.Message);
            }finally{
                if(loading==c){loading=null;Btn("Cancel").Visibility=Visibility.Collapsed;}
                c.Dispose();
            }
        }
        void RefreshBatch() {
            if(!batch.Ready||busy)return;
            ClearStats();Overall(0);
            foreach(var f in batch.Items)if(f.Label!="等待中"&&f.ReadError==null)f.Reset();
            int n=batch.Items.Count;
            Btn("Go").Content="开始批量转换";
            Btn("Go").IsEnabled=batch.Valid>0&&!String.IsNullOrWhiteSpace(Box("Output").Text);
            Text("QueueCount").Text="共 "+n+" 个文件";
            Text("Estimate").Text=batch.Images+" 张  ·  约 "+Hardware.Size(batch.Estimate(Stack));
            Text("FormatTip").Text=Stack?"每个源文件生成一个 Stack.tif，超过 4 GiB 自动使用 BigTIFF。":"每张图像一个 .tif，各子目录从原图编号 1 开始。";
            Text("SourceHint").Text=batch.Valid+" 个可转换"+(batch.Invalid>0?"  ·  "+batch.Invalid+" 个读取失败":"");
            Text("AllLabel").Text="整体进度  ·  "+batch.Valid+" 个待转换";
            if(n==0) {
                Status(batch.SkippedDirs==0?"未找到 .txm 文件":"未找到可用文件，部分目录无法访问",true);
                Detail("请检查输入目录，或勾选“含子目录”。投影文件可通过“选择文件”添加。");return;
            }
            if(batch.Valid==0){Status("没有可转换的文件",true);Detail("请在队列中查看读取失败原因。");return;}
            if(!Btn("Go").IsEnabled){Status("请选择输出文件夹",true);Detail("");return;}
            string warn=(batch.Invalid>0?"  ·  跳过 "+batch.Invalid+" 个无效文件":"")+
                        (batch.SkippedDirs>0?"  ·  "+batch.SkippedDirs+" 个目录无法访问":"")+
                        (batch.Raw>0?"  ·  含 "+batch.Raw+" 个原始投影文件":"");
            Status("批量转换已就绪"+warn,warn.Length>0);
            Detail("每个文件单独新建子目录。同名时自动加序号，已有文件不会被覆盖。");
        }
        void BatchButton() {
            if(!busy){RunBatch();return;}
            SetPaused(!paused);
        }
        void SetPaused(bool value) {
            if(!busy||reporting||stopBatch)return;
            paused=value;
            if(job!=null)job.Pause(value);
            if(value)watch.Stop();else watch.Start();
            UpdateBatch();
        }
        void CancelBatch(bool closing) {
            if(!busy)return;
            if(reporting){closeWhenDone=closing;return;}
            if(!stopBatch) {
                bool wasPaused=paused;
                SetPaused(true);
                var answer=MessageBox.Show(Win,"取消后将停止整个队列，保留已完成的文件。未写完的多页文件将被清理。\n\n确定取消"+(closing?"并退出":"")+"吗？",
                    "SlicePort",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No);
                if(answer!=MessageBoxResult.Yes){SetPaused(wasPaused);return;}
            }
            if(!busy){if(closing)Win.Dispatcher.BeginInvoke(new Action(Win.Close));return;}
            closeWhenDone=closing;StopQueue();
        }
        void StopQueue() {
            stopBatch=true;paused=false;
            if(job!=null)job.Cancel();
            UpdateBatch();
        }
        void UpdateBatch() {
            Btn("Go").Content=paused?"继续转换":"暂停转换";
            Btn("Go").IsEnabled=Btn("Cancel").IsEnabled=!stopBatch&&!reporting;
            Text("AllLabel").Text="整体进度  ·  成功 "+succeeded+" / "+batch.Items.Count+
                (failed>0?"  ·  失败 "+failed:"");
            if(reporting){Status("正在保存批量转换记录…",false);return;}
            if(stopBatch){Status("正在停止队列并清理临时文件…",false);return;}
            if(job==null){Status(paused?"队列已暂停":"正在检查整批所需的磁盘空间…",false);return;}
            long bytes=Interlocked.Read(ref job.BytesWritten);
            long active=Math.Min(bytes,current.Weight);
            Progress(Math.Min(0.999,(double)active/current.Weight));
            Overall(Math.Min(0.999,(double)(settled+active)/batch.Total));
            string state=paused?"已暂停":job.MemoryWait?"等待内存恢复":"当前文件";
            Status(state+"  "+current.Index+" / "+batch.Items.Count+"  ·  "+current.Name,job.MemoryWait);
            string label=paused?"已暂停":job.MemoryWait?"等待内存":Text("Percent").Text;
            if(current.Label!=label)current.Set(label,null,null,true);
            double elapsed=watch.Elapsed.TotalSeconds;
            double speed=elapsed>0.1?(written+active)/elapsed:0;
            double remain=Math.Max(0,batch.Total-settled-active);
            Text("Stats").Text=String.Format("本文件  {0} / {1} {2}      平均  {3}      整批剩余  {4}",
                job.Done,job.Plan.Count,job.Source.Unit,speed>0?Hardware.Size((long)speed)+"/s":"—",
                speed>0&&!paused&&!job.MemoryWait?Duration(Math.Ceiling(remain/speed)):"—");
            Detail("已用时 "+Duration(elapsed)+"    ·    读写缓冲上限 "+job.BufferText+"    ·    "+(job.Folder??"准备输出目录"));
        }
        async Task ConvertItem(QueueItem entry,string root,bool stack) {
            current=entry;
            Queue.ScrollIntoView(entry);Progress(0);
            var v=entry.Source;
            var plan=new Tiff(v,1,v.Count,stack);
            try {
                job=new Job(v,plan,root);
                UpdateBatch();
                var running=job;
                await Task.Run(()=>running.Run());
                entry.Set("已完成",null,running.Folder);
                succeeded++;Progress(1);
            }catch(Exception ex) {
                int saved=job==null||(stack&&job.Done<v.Count)?0:job.Done;
                Progress((double)saved/v.Count);
                if(stopBatch&&ex is OperationCanceledException) {
                    entry.Set("已取消","已保存 "+saved+" / "+v.Count,job==null?null:job.Folder);
                }else {
                    entry.Set("失败",ex.Message,job==null?null:job.Folder);
                    failed++;
                }
            }finally{
                long actual=job==null?0:Interlocked.Read(ref job.BytesWritten);
                written+=actual;
                // Finished attempts count as processed. Cancellation only counts saved images.
                settled+=entry.Label=="已取消"?(long)(fraction*entry.Weight):entry.Weight;
                Overall((double)settled/batch.Total);
                if(job!=null)job.Dispose();
                job=null;current=null;
            }
        }
        async void RunBatch() {
            if(busy||!batch.Ready||batch.Valid==0)return;
            string root;
            try{root=Job.OutputPath(Box("Output").Text);}
            catch(Exception e){Status("请检查输出位置",true);Detail(e.Message);return;}
            bool stack=Stack;
            RefreshBatch();lastFolder=null;
            busy=true;paused=false;stopBatch=false;reporting=false;
            succeeded=0;failed=batch.Invalid;written=0;settled=0;
            Find<Grid>("Settings").IsEnabled=false;
            Btn("Cancel").Visibility=Visibility.Visible;
            watch.Restart();UpdateBatch();
            try {
                await Task.Run(()=>{
                    Directory.CreateDirectory(root);
                    Hardware.CheckDisk(root,batch.Required);
                });
                lastFolder=root;
                foreach(var entry in batch.Items) {
                    if(entry.Source==null)continue;
                    while(paused&&!stopBatch)await Task.Delay(100);
                    if(stopBatch)break;
                    await ConvertItem(entry,root,stack);
                }
                watch.Stop();
                foreach(var entry in batch.Items)if(entry.Label=="等待中")entry.Set("未开始");
                reporting=true;UpdateBatch();
                string note;
                try{note="记录已保存至 "+await Task.Run(()=>Path.Combine(root,batch.WriteLog(root)));}
                catch(Exception ex){note="记录写入失败  ·  "+ex.Message;}
                string summary=stopBatch?"批量转换已取消":failed>0||batch.SkippedDirs>0?"队列处理结束，请检查未转换项":"批量转换完成";
                Status(summary+(batch.SkippedDirs>0?"  ·  无法访问 "+batch.SkippedDirs+" 个目录":""),failed>0||batch.SkippedDirs>0);
                Text("QueueCount").Text="成功 "+succeeded+"  ·  失败 "+failed;
                Text("Stats").Text="成功 "+succeeded+" 个    ·    失败 "+failed+" 个    ·    未完成 "+(batch.Items.Count-failed-succeeded)+" 个    ·    用时 "+watch.Elapsed.TotalSeconds.ToString("0.0")+" 秒";
                Detail(note);
            }catch(Exception e){Status("批量转换未完成",true);Detail(e.Message);}
            finally {
                watch.Stop();busy=false;reporting=false;
                Btn("Open").Visibility=Show(lastFolder!=null);
                Btn("Cancel").Visibility=Visibility.Collapsed;
                Find<Grid>("Settings").IsEnabled=true;
                Btn("Go").IsEnabled=true;Btn("Go").Content="再次批量转换";
                if(closeWhenDone)Win.Close();
            }
        }
    }
}
