using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

[assembly: AssemblyTitle("Drive Setup")]
[assembly: AssemblyDescription("Windows 11 drive installer and setup USB creator")]
[assembly: AssemblyVersion("3.0.0.0")]
[assembly: AssemblyFileVersion("3.0.0.0")]

namespace DriveSetup {
    static class Program {
        [STAThread]
        static void Main() {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            try {
                using (var id = WindowsIdentity.GetCurrent()) {
                    if (!(new WindowsPrincipal(id)).IsInRole(WindowsBuiltInRole.Administrator)) {
                        MessageBox.Show("Windows administrator approval is required. Reopen the app and approve the Windows prompt.", "Drive Setup",MessageBoxButtons.OK,MessageBoxIcon.Warning);
                        return;
                    }
                }
                bool first;
                using (var gate = new Mutex(true, @"Global\DriveSetup.SingleInstance.v2", out first)) {
                    if (!first) { MessageBox.Show("Drive Setup is already open.", "Drive Setup"); return; }
                    try { Application.Run(new SetupWindow()); }
                    finally { gate.ReleaseMutex(); }
                }
            } catch (Exception ex) {
                MessageBox.Show(ex.Message, "Drive Setup could not open", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }

    static class Data {
        internal static string S(IDictionary<string, object> v, string key) { object o; return v.TryGetValue(key,out o) && o!=null ? Convert.ToString(o,CultureInfo.InvariantCulture) : ""; }
        internal static int I(IDictionary<string, object> v, string key) { return Int32.Parse(S(v,key), CultureInfo.InvariantCulture); }
        internal static long L(IDictionary<string, object> v, string key) { return Int64.Parse(S(v,key), CultureInfo.InvariantCulture); }
        internal static string Size(long value) { return (value/1000000000d).ToString("0.#",CultureInfo.CurrentCulture)+" GB"; }
        internal static IEnumerable<Dictionary<string,object>> Rows(IDictionary<string,object> v,string key) {
            object value;
            if (!v.TryGetValue(key,out value) || !(value is IEnumerable)) yield break;
            foreach (object row in (IEnumerable)value) {
                var obj = row as Dictionary<string,object>;
                if (obj!=null) yield return obj;
            }
        }
    }
    sealed class Device {
        internal int Number; internal long Bytes; internal string Title, Bus, Blocked, Key, Serial;
        internal bool Usb { get { return Bus.Equals("USB",StringComparison.OrdinalIgnoreCase); } }
        internal Device(Dictionary<string,object> obj) { Number=Data.I(obj,"number"); Bytes=Data.L(obj,"bytes"); Title=Data.S(obj,"title"); Bus=Data.S(obj,"bus"); Blocked=Data.S(obj,"blocked"); Key=Data.S(obj,"key"); Serial=Data.S(obj,"serial"); }
        public override string ToString() {
            return Title+"  •  "+Data.Size(Bytes)+"  •  Disk "+Number;
        }
    }
    sealed class Edition {
        internal readonly int Index;
        internal readonly string Name;
        internal Edition(int index,string name) { Index=index; Name=name; }
        public override string ToString() { return Name; }
    }
    sealed class WorkerError : Exception {
        internal readonly string LogPath;
        internal WorkerError(string message,string log) : base(message) { LogPath=log; }
    }
    static class Engine {
        private const string Bootstrap =
            "$ErrorActionPreference='Stop'; $data=[Console]::ReadLine(); "+
            "if (-not $data) { exit 2 }; "+
            "& ([ScriptBlock]::Create([Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($data))))";
        internal static readonly string AppPath = Assembly.GetExecutingAssembly().Location;
        private static readonly string Payload = LoadPayload();
        private static string LoadPayload() {
            using(var s=Assembly.GetExecutingAssembly().GetManifestResourceStream("DriveSetup.Engine.ps1")) {
                if(s==null) throw new InvalidOperationException("The app is missing its embedded installer.");
                using(var m=new MemoryStream()) { s.CopyTo(m); return Convert.ToBase64String(m.ToArray()); }
            }
        }
        internal static Task<Dictionary<string,object>> Request(Dictionary<string,object> request, Action<string,int> status) {
            return Task.Run(() => {
                var codec=new JavaScriptSerializer();
                var stderr=new StringBuilder();
                Dictionary<string,object> result=null, error=null;
                var psi=new ProcessStartInfo {
                    FileName=Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\powershell.exe"),
                    Arguments="-NoLogo -NoProfile -NonInteractive -EncodedCommand "+Convert.ToBase64String(Encoding.Unicode.GetBytes(Bootstrap)),
                    UseShellExecute=false, CreateNoWindow=true, RedirectStandardInput=true, RedirectStandardOutput=true,
                    RedirectStandardError=true, WorkingDirectory=Environment.SystemDirectory
                };
                using(var p=new Process { StartInfo=psi }) {
                    p.ErrorDataReceived += (s,e) => {
                        if(e.Data!=null) lock(stderr) { if(stderr.Length<6000) stderr.AppendLine(e.Data); }
                    };
                    if(!p.Start()) throw new InvalidOperationException("The Windows installer worker could not open.");
                    p.BeginErrorReadLine();
                    p.StandardInput.WriteLine(Payload);
                    p.StandardInput.WriteLine(Convert.ToBase64String(Encoding.UTF8.GetBytes(codec.Serialize(request))));
                    p.StandardInput.Close();
                    string line;
                    while((line=p.StandardOutput.ReadLine())!=null) {
                        int cut=line.IndexOf(' ');
                        if(cut<0) continue;
                        string kind=line.Substring(0,cut);
                        if(kind!="STATUS" && kind!="RESULT" && kind!="ERROR") continue;
                        var data=codec.Deserialize<Dictionary<string,object>>(Encoding.UTF8.GetString(Convert.FromBase64String(line.Substring(cut+1))));
                        if(kind=="STATUS") status(Data.S(data,"message"),Data.I(data,"percent"));
                        else if(kind=="ERROR") error=data;
                        else result=data;
                    }
                    p.WaitForExit();
                    if(error!=null) throw new WorkerError(Data.S(error,"message"),Data.S(error,"log"));
                    if(p.ExitCode!=0 || result==null) {
                        string detail; lock(stderr) { detail=stderr.ToString().Trim(); }
                        if(detail.Length>650) detail=detail.Substring(0,650);
                        throw new WorkerError("The Windows worker ended without verification (code "+p.ExitCode+"). "+detail,"");
                    }
                }
                return result;
            });
        }
    }

    static class Flow {
        internal const int Image=0, Target=1, Review=2, Work=3;
        internal static bool CanProceed(int page, bool busy, bool image, bool target, bool edition, bool planned) {
            return !busy && (page==Image ? image : page==Target ? image && target && edition : page==Review && planned);
        }
        internal static string ErasePhrase(int disk) { return "ERASE DISK "+disk.ToString(CultureInfo.InvariantCulture); }
        internal static bool CorrectErase(string text,int disk) { return String.Equals(text,ErasePhrase(disk),StringComparison.Ordinal); }
    }

    static class Skin {
        internal static readonly Color Ink=Color.FromArgb(23,36,58), Text=Color.FromArgb(66,84,109),
            Blue=Color.FromArgb(21,83,174), LightBlue=Color.FromArgb(227,239,253),
            Border=Color.FromArgb(205,217,233), Surface=Color.FromArgb(239,244,250),
            Red=Color.FromArgb(145,40,30), PaleRed=Color.FromArgb(255,237,233);

        internal static Label Label(string text,float size,bool bold=false,Color? color=null) {
            return new Label {Text=text,Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleLeft,
                Font=new Font("Segoe UI",size,bold?FontStyle.Bold:FontStyle.Regular),
                ForeColor=color??Ink,Margin=new Padding(0),AutoEllipsis=true};
        }
        internal static void Button(Button b,string label,bool primary=false,bool danger=false) {
            b.Text=label; b.Dock=DockStyle.Fill; b.Margin=new Padding(4,4,0,4); b.FlatStyle=FlatStyle.Flat;
            b.BackColor=primary?(danger?Red:Blue):Color.White;
            b.ForeColor=primary?Color.White:Ink; b.FlatAppearance.BorderColor=primary?b.BackColor:Border;
            b.FlatAppearance.MouseOverBackColor=primary?(danger?Color.FromArgb(119,28,20):Color.FromArgb(18,65,139)):LightBlue;
            b.UseVisualStyleBackColor=false; b.Font=new Font("Segoe UI",10F,FontStyle.Bold);
        }
        internal static TableLayoutPanel Rows(params int[] heights) {
            var t=new TableLayoutPanel {ColumnCount=2,RowCount=heights.Length,Dock=DockStyle.Top,
                AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,BackColor=Color.White,
                Padding=new Padding(24,14,24,16),Margin=new Padding(0),TabStop=false};
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100)); t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,145));
            foreach(int h in heights) t.RowStyles.Add(new RowStyle(SizeType.Absolute,h));
            return t;
        }
        internal static void Wide(TableLayoutPanel t,Control c,int row) { t.Controls.Add(c,0,row); t.SetColumnSpan(c,2); }
        internal static void Field(TextBox t,string name,bool secret=false) {
            t.Dock=DockStyle.Fill; t.AccessibleName=name; t.UseSystemPasswordChar=secret;
            t.Font=new Font("Segoe UI",11F); t.Margin=new Padding(0,5,8,4);
        }
        internal static void Combo(ComboBox c,string name) {
            c.Dock=DockStyle.Fill;c.DropDownStyle=ComboBoxStyle.DropDownList;c.Margin=new Padding(0,4,8,4);
            c.AccessibleName=name;c.Font=new Font("Segoe UI",11F);c.IntegralHeight=false;c.DropDownHeight=240;
        }
    }

    sealed class SetupWindow : Form {
        readonly ComboBox devices=new ComboBox(), editions=new ComboBox();
        readonly RadioButton usb=new RadioButton(), spare=new RadioButton();
        readonly TextBox source=new TextBox();
        readonly Button browse=new Button(), refresh=new Button(), advanced=new Button(), back=new Button(), next=new Button(), close=new Button(), showDetails=new Button();
        readonly Label info=Skin.Label("",10,false,Skin.Text), targetNote=Skin.Label("",10,false,Skin.Text),
            optionBadge=Skin.Label("",10,false,Skin.Text), status=Skin.Label("",10,false,Skin.Text),
            reviewDrive=Skin.Label("",13,true), reviewImage=Skin.Label("",10,false,Skin.Text), reviewEdition=Skin.Label("",10,false,Skin.Text),
            reviewAction=Skin.Label("",12,true), reviewWarning=Skin.Label("  This will erase everything on the selected drive.",10,true,Skin.Red),
            reviewState=Skin.Label("",10,false,Skin.Text), workTitle=Skin.Label("",20,true), workStatus=Skin.Label("",11,false,Skin.Text);
        readonly TextBox workDetail=new TextBox();
        readonly Label[] stepLabels=new Label[3];
        readonly Panel host=new Panel();
        readonly TableLayoutPanel[] pages=new TableLayoutPanel[4];
        readonly ProgressBar progress=new ProgressBar();
        readonly LinkLabel logLink=new LinkLabel();
        readonly ToolTip tips=new ToolTip();
        readonly List<Edition> isoEditions=new List<Edition>();
        readonly List<Device> allDevices=new List<Device>();
        Options options=new Options();
        Dictionary<string,object> verifiedPlan;
        int page=Flow.Image;
        bool busy, quiet, succeeded, scanFailed;
        string isoPath="",isoBuild="", logPath="";
        Device Device {get{return devices.SelectedItem as Device;}}
        Edition Edition {get{return editions.SelectedItem as Edition;}}

        internal SetupWindow() {
            Text="Drive Setup | Guided Windows 11";
            Icon=Icon.ExtractAssociatedIcon(Engine.AppPath);
            Font=new Font("Segoe UI",10F);
            AutoScaleMode=AutoScaleMode.Dpi; StartPosition=FormStartPosition.CenterScreen;
            ClientSize=new Size(685,600);MinimumSize=new Size(570,482);
            ForeColor=Skin.Ink;BackColor=Skin.Surface;KeyPreview=true;

            var frame=new TableLayoutPanel {Dock=DockStyle.Fill,ColumnCount=1,RowCount=4,Padding=new Padding(20,8,20,8),Margin=new Padding(0),BackColor=Skin.Surface};
            frame.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            foreach(var style in new [] {new RowStyle(SizeType.Absolute,83),new RowStyle(SizeType.Absolute,44),new RowStyle(SizeType.Percent,100),new RowStyle(SizeType.Absolute,62)}) frame.RowStyles.Add(style);
            Controls.Add(frame);
            var hero=new TableLayoutPanel {Dock=DockStyle.Fill,ColumnCount=1,RowCount=2,Margin=new Padding(0),BackColor=Skin.Surface};
            hero.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));hero.RowStyles.Add(new RowStyle(SizeType.Absolute,49));hero.RowStyles.Add(new RowStyle(SizeType.Absolute,28));
            hero.Controls.Add(Skin.Label("Drive Setup",25,true),0,0);
            hero.Controls.Add(Skin.Label("Set up Windows 11 on a USB or spare drive",11,false,Skin.Text),0,1);frame.Controls.Add(hero,0,0);

            var tracker=new TableLayoutPanel {Dock=DockStyle.Fill,ColumnCount=3,RowCount=1,Margin=new Padding(0,0,0,9),TabStop=false};
            for(int i=0;i<3;i++){
                tracker.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100f/3f));
                var lab=Skin.Label(new []{"1   Windows file","2   Destination","3   Review"}[i],10,true);
                lab.TextAlign=ContentAlignment.MiddleCenter;lab.Margin=new Padding(0,0,i==2?0:5,0);tracker.Controls.Add(lab,i,0);stepLabels[i]=lab;
            }
            frame.Controls.Add(tracker,0,1);
            host.Dock=DockStyle.Fill;host.AutoScroll=true;host.BackColor=Color.White;host.Margin=new Padding(0);
            frame.Controls.Add(host,0,2);
            BuildImage();BuildTarget();BuildReview();BuildWork();

            var footer=new TableLayoutPanel {Dock=DockStyle.Fill,ColumnCount=4,RowCount=1,Margin=new Padding(0),Padding=new Padding(0,8,0,0)};
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100)); footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,87));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,88));footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,155));
            footer.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            status.AccessibleName="Current status";footer.Controls.Add(status,0,0);
            Skin.Button(close,"&Close");footer.Controls.Add(close,1,0);
            Skin.Button(back,"&Back");footer.Controls.Add(back,2,0);
            footer.Controls.Add(next,3,0);frame.Controls.Add(footer,0,3);

            browse.Click+=async(s,e)=>await BrowseIso();
            refresh.Click+=async(s,e)=>await RefreshDrives(true);
            advanced.Click+=(s,e)=>EditOptions();
            usb.CheckedChanged+=(s,e)=>{if(usb.Checked) ModeChanged();};
            spare.CheckedChanged+=(s,e)=>{if(spare.Checked) ModeChanged();};
            devices.SelectedIndexChanged+=(s,e)=>{if(!quiet){FillEditions();Apply();}};
            editions.SelectedIndexChanged+=(s,e)=>{if(!quiet) Apply();};
            showDetails.Click+=(s,e)=>{if(verifiedPlan!=null) using(var dialog=new ConfirmWindow(verifiedPlan,isoPath,true)) dialog.ShowDialog(this);};
            next.Click+=async(s,e)=>await Advance();
            back.Click+=(s,e)=>GoBack();
            close.Click+=(s,e)=>Close();
            logLink.LinkClicked+=(s,e)=>{if(Directory.Exists(logPath)) Process.Start(new ProcessStartInfo {FileName=logPath,UseShellExecute=true});};
            FormClosing+=(s,e)=>{
                if(busy&&e.CloseReason==CloseReason.UserClosing){e.Cancel=true;return;}
                options.ClearSecret();
            };
            tips.SetToolTip(source,"Full file path is shown here after the ISO is selected.");
            tips.SetToolTip(devices,"Only eligible drives for your chosen task are listed.");
            ShowPage(Flow.Image);Say("Nothing has been changed.");
        }

        TableLayoutPanel Page(int id,string title,string subtitle,params int[] tail) {
            var heights=new List<int>{42,31,9};heights.AddRange(tail);
            var p=Skin.Rows(heights.ToArray());
            Skin.Wide(p,Skin.Label(title,20,true),0);
            Skin.Wide(p,Skin.Label(subtitle,11,false,Skin.Text),1);
            pages[id]=p; return p;
        }

        void BuildImage() {
            var p=Page(Flow.Image,"Choose your Windows file","Pick the Windows 11 ISO you downloaded.",25,42,37,43);
            Skin.Wide(p,Skin.Label("Windows 11 ISO",10,true),3);
            Skin.Field(source,"Windows ISO file");source.ReadOnly=true;source.BackColor=Color.White;source.Text="No file selected";
            p.Controls.Add(source,0,4);Skin.Button(browse,"&Browse…",true);p.Controls.Add(browse,1,4);
            info.Text="Drive Setup reads the file first. It doesn’t write to a drive yet.";
            Skin.Wide(p,info,5);
            var tip=Skin.Label("  Tip: Look in Downloads for a file ending in .iso.",10,false,Skin.Text);tip.BackColor=Skin.Surface;
            Skin.Wide(p,tip,6);
        }

        void BuildTarget() {
            var p=Page(Flow.Target,"Choose where Windows goes","Pick a task, then select the exact drive you want to use.",39,39,21,35,27,20,35,34);
            ConfigureChoice(usb,"Create a setup USB");
            ConfigureChoice(spare,"Install Windows on a spare drive");
            Skin.Wide(p,usb,3);Skin.Wide(p,spare,4);
            Skin.Wide(p,Skin.Label("Destination drive",10,true),5);
            Skin.Combo(devices,"Destination drive");p.Controls.Add(devices,0,6);
            Skin.Button(refresh,"&Refresh drives");p.Controls.Add(refresh,1,6);
            Skin.Wide(p,targetNote,7);
            Skin.Wide(p,Skin.Label("Windows edition",10,true),8);
            Skin.Combo(editions,"Windows edition");Skin.Wide(p,editions,9);
            p.Controls.Add(optionBadge,0,10);Skin.Button(advanced,"More &options…");p.Controls.Add(advanced,1,10);
        }

        void ConfigureChoice(RadioButton radio,string label) {
            radio.Text=label;radio.Dock=DockStyle.Fill;radio.Font=new Font("Segoe UI",12F,FontStyle.Bold);
            radio.Padding=new Padding(10,0,0,0);radio.Margin=new Padding(0,0,0,4);radio.BackColor=Skin.Surface;
            radio.AccessibleName=label;
        }

        void BuildReview() {
            var p=Page(Flow.Review,"Review before you erase","Make sure the drive below is the one you want to erase.",32,35,30,28,42,41,34);
            reviewAction.BackColor=Skin.LightBlue; reviewAction.Padding=new Padding(9,0,0,0);
            Skin.Wide(p,reviewAction,3); Skin.Wide(p,reviewDrive,4); Skin.Wide(p,reviewImage,5);Skin.Wide(p,reviewEdition,6);
            reviewWarning.BackColor=Skin.PaleRed; Skin.Wide(p,reviewWarning,7);
            Skin.Wide(p,reviewState,8);
            Skin.Button(showDetails,"View &details");p.Controls.Add(showDetails,1,9);
        }

        void BuildWork() {
            var p=Skin.Rows(49,38,36,128,33);pages[Flow.Work]=p;
            Skin.Wide(p,workTitle,0);Skin.Wide(p,workStatus,1);
            progress.Dock=DockStyle.Fill;progress.Margin=new Padding(0,8,0,8);progress.AccessibleName="Drive setup progress";Skin.Wide(p,progress,2);
            workDetail.Multiline=true;workDetail.ReadOnly=true;workDetail.BorderStyle=BorderStyle.None;workDetail.Dock=DockStyle.Fill;
            workDetail.BackColor=Color.White;workDetail.ForeColor=Skin.Text;workDetail.Font=new Font("Segoe UI",11F);
            workDetail.ScrollBars=ScrollBars.Vertical;workDetail.AccessibleName="What to do next";Skin.Wide(p,workDetail,3);
            logLink.Text="Open setup logs";logLink.Dock=DockStyle.Fill;logLink.LinkColor=Skin.Blue;
            logLink.TextAlign=ContentAlignment.MiddleLeft;logLink.Visible=false;Skin.Wide(p,logLink,4);
        }

        void ShowPage(int value) {
            page=value;host.SuspendLayout();
            try {host.Controls.Clear();host.Controls.Add(pages[page]);host.AutoScrollPosition=Point.Empty;}
            finally {host.ResumeLayout(true);}
            Apply();
        }
        void Say(string text) {status.Text=text;tips.SetToolTip(status,text);}
        void SetBusy(bool on) {busy=on;Apply();}
        bool HasMode {get{return usb.Checked||spare.Checked;}}
        void Apply() {
            for(int i=0;i<stepLabels.Length;i++){
                int step=Math.Min(page,2);
                stepLabels[i].BackColor=step==i?Skin.Blue:i<step?Skin.LightBlue:Color.White;
                stepLabels[i].ForeColor=step==i?Color.White:Skin.Text;
                stepLabels[i].AccessibleName=(step==i?"Current step: ":i<step?"Completed: ":"")+stepLabels[i].Text;
            }
            Skin.Button(next,page==Flow.Review?"Confirm &erase…":page==Flow.Work?(succeeded?"&Done":"Back to &review"):"&Continue",true,page==Flow.Review);
            browse.Enabled=!busy;refresh.Enabled=!busy;advanced.Enabled=!busy&&HasMode;usb.Enabled=spare.Enabled=!busy;
            devices.Enabled=!busy&&HasMode&&devices.Items.Count>0;editions.Enabled=!busy&&Device!=null&&editions.Items.Count>0;
            showDetails.Enabled=!busy&&verifiedPlan!=null; close.Enabled=!busy;
            back.Visible=page==Flow.Target||page==Flow.Review;back.Enabled=!busy;
            next.Enabled=page==Flow.Work ? !busy : Flow.CanProceed(page,busy,isoPath!="",Device!=null,Edition!=null,verifiedPlan!=null);
            if(page==Flow.Target) {
                var d=Device;
                targetNote.Text=!HasMode?"Choose a task to see its available drives.":busy?"Checking connected drives…":
                    d!=null?SkinTargetHint(d):scanFailed?"Drive scan didn’t finish. Use Refresh drives to try again.":
                    devices.Items.Count==0?(usb.Checked?"No available setup USB. Plug one in and refresh.":"No eligible spare drive was found."):"Protected drives are hidden. No drive is picked automatically.";
                tips.SetToolTip(targetNote,targetNote.Text);
                optionBadge.Text=options.Description();
            }
        }

        string SkinTargetHint(Device d) {
            return "Disk "+d.Number.ToString(CultureInfo.InvariantCulture)+"  •  "+Data.Size(d.Bytes)+"  •  The whole drive will be erased.";
        }

        void ModeChanged() {
            if(quiet) return;
            if(!usb.Checked) options.Compatibility=false;
            verifiedPlan=null; FillDevices(null);Apply();
        }
        void FillDevices(string keepKey) {
            quiet=true;devices.BeginUpdate();
            try{
                devices.Items.Clear();int keep=-1;
                foreach(var d in allDevices) {
                    if(!HasMode||d.Blocked!=""||d.Usb!=usb.Checked) continue;
                    if(keepKey!=null&&keepKey==d.Key) keep=devices.Items.Count;
                    devices.Items.Add(d);
                }
                devices.SelectedIndex=keep;
            } finally {devices.EndUpdate();quiet=false;}
            FillEditions();
        }
        void FillEditions() {
            int? previous=Edition==null?(int?)null:Edition.Index;
            quiet=true;editions.BeginUpdate();
            try{
                editions.Items.Clear();
                if(Device==null) return;
                bool isUsb=Device.Usb;
                if(isUsb&&isoEditions.Count>0) editions.Items.Add(new Edition(0,"Choose later in Windows Setup"));
                foreach(var item in isoEditions) editions.Items.Add(item);
                int keep=-1;
                for(int i=0;i<editions.Items.Count;i++) if(((Edition)editions.Items[i]).Index==previous) keep=i;
                editions.SelectedIndex=keep>=0?keep:(isUsb||editions.Items.Count==1?0:-1);
            } finally{editions.EndUpdate();quiet=false;}
        }
        Dictionary<string,object> Request(string action,Device d=null,Edition ed=null,string confirm="",string digest="") {
            bool config=action=="plan"||action=="run";
            return new Dictionary<string,object>{{"action",action},{"appPath",Engine.AppPath},{"iso",isoPath},{"number",d==null?-1:d.Number},
                {"key",d==null?"":d.Key},{"index",ed==null?0:ed.Index},{"confirmation",confirm},{"digest",digest},
                {"skipTpm",config&&d!=null&&d.Usb&&options.Compatibility},{"localName",config?options.LocalName:""},
                {"localPassword",config?options.Password:""},{"expectedSha256",config?options.Checksum:""}};
        }
        void Phase(string text,int percent){
            if(IsDisposed||!IsHandleCreated)return;
            try{BeginInvoke(new Action(()=>{if(!busy)return;if(page==Flow.Work) WorkProgress(text,percent);else Say(text);}));}
            catch(InvalidOperationException){}
        }
        void WorkProgress(string text,int percent){
            workStatus.Text=text; tips.SetToolTip(workStatus,text);
            progress.Style=percent<0?ProgressBarStyle.Marquee:ProgressBarStyle.Continuous;
            if(percent>=0)progress.Value=Math.Min(100,Math.Max(0,percent));
        }
        void SetLogs(string path) {logPath=path;logLink.Visible=path!="";}
        string ErrorMessage(Exception ex) {
            var worker=ex as WorkerError;if(worker!=null&&worker.LogPath!="")SetLogs(worker.LogPath);
            string t=ex.Message;
            return options.Password!=""?t.Replace(options.Password,"[password hidden]"):t;
        }
        async Task BrowseIso() {
            if(busy)return;
            using(var dlg=new OpenFileDialog{Title="Choose a Windows 11 ISO",Filter="Windows ISO (*.iso)|*.iso",CheckFileExists=true,Multiselect=false,RestoreDirectory=true}){
                string downloads=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Downloads");
                if(Directory.Exists(downloads))dlg.InitialDirectory=downloads;
                if(dlg.ShowDialog(this)!=DialogResult.OK)return;
                isoPath=dlg.FileName;source.Text=isoPath;options.Checksum="";isoEditions.Clear();allDevices.Clear();verifiedPlan=null;
                FillDevices(null);
                SetBusy(true);Say("Checking the Windows file…");
                try{
                    var answer=await Engine.Request(Request("inspect"),Phase);
                    isoBuild=Data.S(answer,"version");
                    foreach(var x in Data.Rows(answer,"editions"))isoEditions.Add(new Edition(Data.I(x,"index"),Data.S(x,"name")));
                    if(isoEditions.Count==0)throw new InvalidOperationException("No compatible Windows 11 editions were found in that file.");
                    info.Text="Windows 11 image recognised  •  "+isoEditions.Count.ToString(CultureInfo.InvariantCulture)+(isoEditions.Count==1?" edition":" editions");
                    Say("File ready. Continue to choose a drive.");
                }catch(Exception ex){
                    isoPath="";source.Text="No usable file selected";
                    info.Text="Choose a Windows 11 x64 ISO and try again.";Say("The file could not be opened.");
                    MessageBox.Show(this,ErrorMessage(ex),"Check the Windows file",MessageBoxButtons.OK,MessageBoxIcon.Warning);
                }finally{SetBusy(false);}
            }
        }
        async Task RefreshDrives(bool preserve) {
            if(busy)return;
            string keep=preserve&&Device!=null?Device.Key:null;
            SetBusy(true);Say("Finding safe destination choices…");scanFailed=false;
            try{
                var answer=await Engine.Request(Request("devices"),Phase);
                allDevices.Clear();foreach(var x in Data.Rows(answer,"devices"))allDevices.Add(new Device(x));
                FillDevices(keep);Say("Nothing has been erased.");
            }catch(Exception ex){
                scanFailed=true;allDevices.Clear();FillDevices(null);Say("Drive check failed.");
                MessageBox.Show(this,ErrorMessage(ex),"Drive scan did not finish",MessageBoxButtons.OK,MessageBoxIcon.Warning);
            }finally{SetBusy(false);}
        }
        void EditOptions(){
            using(var dialog=new OptionsWindow(options,usb.Checked)) if(dialog.ShowDialog(this)==DialogResult.OK){
                options.ClearSecret();options=dialog.Result;verifiedPlan=null;Apply();
            }
        }
        async Task Advance(){
            if(!next.Enabled||busy)return;
            if(page==Flow.Image){
                ShowPage(Flow.Target);
                await RefreshDrives(true);
            }else if(page==Flow.Target){
                await VerifyReview();
            }else if(page==Flow.Review){
                await Run();
            }else if(succeeded){
                Close();
            }else{
                await VerifyReview();
            }
        }
        void GoBack(){
            if(busy)return;
            verifiedPlan=null;
            if(page==Flow.Review)ShowPage(Flow.Target);
            else if(page==Flow.Target)ShowPage(Flow.Image);
            Say("Nothing will be written without your confirmation.");
        }
        async Task VerifyReview(){
            var d=Device;var ed=Edition;
            if(d==null||ed==null||isoPath==""){ShowPage(Flow.Target);Say("Choose a drive and Windows edition.");return;}
            verifiedPlan=null;
            reviewAction.Text=d.Usb?"  Create a Windows setup USB":"  Install Windows on this spare drive";
            reviewDrive.Text=d.Title+"  •  "+Data.Size(d.Bytes)+"  •  Disk "+d.Number.ToString(CultureInfo.InvariantCulture);
            reviewImage.Text="File: "+Path.GetFileName(isoPath)+(isoBuild==""?"":"  •  Build "+isoBuild);
            reviewEdition.Text="Edition: "+ed.Name;
            reviewState.Text="Checking the drive and file. This does not erase anything.";
            ShowPage(Flow.Review);SetBusy(true);Say("Checking before erasing…");
            try{
                verifiedPlan=await Engine.Request(Request("plan",d,ed),Phase);
                reviewDrive.Text=Data.S(verifiedPlan,"model")+"  •  "+Data.Size(Data.L(verifiedPlan,"bytes"))+"  •  Disk "+Data.I(verifiedPlan,"number").ToString(CultureInfo.InvariantCulture);
                reviewEdition.Text="Edition: "+Data.S(verifiedPlan,"edition");
                reviewState.Text="Checked. Back up the destination before continuing.";
                Say("No data has been erased.");
            }catch(Exception ex){
                reviewState.Text="Could not verify this choice. Go back and check the drive.";
                Say("No data was changed.");
                MessageBox.Show(this,ErrorMessage(ex),"Cannot prepare this drive",MessageBoxButtons.OK,MessageBoxIcon.Warning);
            }finally{SetBusy(false);}
        }
        async Task Run(){
            var d=Device;var ed=Edition;var plan=verifiedPlan;
            if(d==null||ed==null||plan==null)return;
            string confirmation;
            using(var confirm=new ConfirmWindow(plan,isoPath,false)){
                if(confirm.ShowDialog(this)!=DialogResult.OK)return;
                confirmation=confirm.Confirmation;
            }
            if(!Flow.CorrectErase(confirmation,d.Number))return;
            succeeded=false;SetLogs("");workTitle.Text=d.Usb?"Preparing your setup USB":"Installing Windows on the spare drive";
            workDetail.Text="Keep the selected drive connected. You can close this app when it finishes.";
            ShowPage(Flow.Work);SetBusy(true);WorkProgress("Rechecking the exact destination…",-1);
            Say("Drive setup in progress.");
            try{
                var result=await Engine.Request(Request("run",d,ed,confirmation,Data.S(plan,"digest")),Phase);
                succeeded=true;workTitle.Text=Data.S(result,"message");
                WorkProgress("Finished checking the written files.",100);SetLogs(Data.S(result,"log"));
                string warning=Data.S(result,"warning");
                workDetail.Text=Data.S(result,"detail")+(warning==""?"":"\r\n\r\n"+warning);
                Say("Ready for your next step.");
                FillDevices(null);
            }catch(Exception ex){
                workTitle.Text="Setup stopped";
                WorkProgress("The drive may have changed. Review the error below.",0);
                workDetail.Text=ErrorMessage(ex);Say("Check the destination before trying again.");
            }finally{
                if(options.LocalName!=""){options.LocalName="";options.ClearSecret();}
                verifiedPlan=null;SetBusy(false);
            }
        }
    }
    sealed class Options {
        internal string Checksum="",LocalName="",Password="";
        internal bool Compatibility;
        internal void ClearSecret(){Password="";}
        internal string Description(){
            var a=new List<string>();
            if(LocalName!="")a.Add("Local account");
            if(Compatibility)a.Add("USB compatibility");
            if(Checksum!="")a.Add("ISO checksum");
            return a.Count==0?"Standard setup options":String.Join("  •  ",a);
        }
    }

    sealed class OptionsWindow : Form {
        readonly TextBox name=new TextBox(), secret=new TextBox(), repeat=new TextBox(), hash=new TextBox();
        readonly CheckBox local=new CheckBox(), oldPc=new CheckBox();
        readonly TableLayoutPanel content;
        readonly Label guidance=Skin.Label("",9,false,Skin.Text), error=Skin.Label("",9,false,Skin.Red);
        readonly Button apply=new Button();
        readonly Control[] fields=new Control[6];
        internal Options Result {get;private set;}
        static readonly HashSet<string> Reserved=new HashSet<string>(new []{
            "Administrator","Administrators","Guest","Guests","DefaultAccount","WDAGUtilityAccount","defaultuser0","SYSTEM","Users","None","Everyone","LocalService","NetworkService","Support_388945a0","Default","Public"
        },StringComparer.OrdinalIgnoreCase);

        internal OptionsWindow(Options prior,bool usb) {
            Text="Setup options";Font=new Font("Segoe UI",10F);AutoScaleMode=AutoScaleMode.Dpi;
            ClientSize=new Size(554,585);MinimumSize=new Size(496,456);StartPosition=FormStartPosition.CenterParent;
            ShowInTaskbar=false;MinimizeBox=false;MaximizeBox=false;BackColor=Skin.Surface;
            var frame=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=2,Padding=new Padding(13),BackColor=Skin.Surface};
            frame.RowStyles.Add(new RowStyle(SizeType.Percent,100));frame.RowStyles.Add(new RowStyle(SizeType.Absolute,50));frame.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            Controls.Add(frame);
            var scroll=new Panel{Dock=DockStyle.Fill,AutoScroll=true,BackColor=Color.White,Margin=new Padding(0)};
            frame.Controls.Add(scroll,0,0);
            content=Skin.Rows(39,31,24,30,23,26,35,41,0,0,0,0,0,0,37);
            scroll.Controls.Add(content);
            Skin.Wide(content,Skin.Label("More setup options",19,true),0);
            Skin.Wide(content,Skin.Label("Leave these off for a standard installation.",10,false,Skin.Text),1);
            Skin.Wide(content,Skin.Label("ISO checksum (optional)",10,true),2);
            Skin.Field(hash,"ISO checksum");hash.MaxLength=64;hash.Text=prior.Checksum;Skin.Wide(content,hash,3);
            Skin.Wide(content,Skin.Label("Use only a SHA-256 from a trusted source.",9,false,Skin.Text),4);
            oldPc.Text="Skip the TPM check on the setup USB"; oldPc.Dock=DockStyle.Fill;oldPc.Margin=new Padding(0);
            oldPc.Enabled=usb;oldPc.Checked=usb&&prior.Compatibility;Skin.Wide(content,oldPc,5);
            Skin.Wide(content,Skin.Label(usb?"Uses a modified setup USB. Unsupported PCs may not receive updates.":"Only available when creating a setup USB.",9,false,Skin.Text),6);
            local.Text="Prepare an offline local administrator";local.CheckAlign=ContentAlignment.MiddleLeft;local.Dock=DockStyle.Fill;local.Margin=new Padding(0);
            local.Checked=prior.LocalName!="";Skin.Wide(content,local,7);
            name.Text=prior.LocalName;secret.Text=repeat.Text=prior.Password; name.MaxLength=20;secret.MaxLength=repeat.MaxLength=64;
            Skin.Field(name,"Local account name");Skin.Field(secret,"Temporary local password",true);Skin.Field(repeat,"Confirm temporary local password",true);
            fields[0]=Skin.Label("Local account name",10,true);fields[1]=name;fields[2]=Skin.Label("Temporary password",10,true);
            fields[3]=secret;fields[4]=Skin.Label("Repeat password",10,true);fields[5]=repeat;
            for(int i=0;i<fields.Length;i++)Skin.Wide(content,fields[i],8+i);
            // A wrapping note is kept separate from ordinary local option errors.
            guidance.Text=usb?"Keep the USB private. Change the temporary password and remove the answer file after setup.":
                "You still need this password at first sign-in. Change it immediately after setup.";
            Skin.Wide(content,guidance,14);

            var footer=new TableLayoutPanel {Dock=DockStyle.Fill,ColumnCount=4,RowCount=1,Padding=new Padding(0,4,0,0),Margin=new Padding(0)};
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,82));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,111));footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,6));
            footer.RowStyles.Add(new RowStyle(SizeType.Percent,100));footer.Controls.Add(error,0,0);
            var cancel=new Button{DialogResult=DialogResult.Cancel};
            Skin.Button(cancel,"Cancel");footer.Controls.Add(cancel,1,0);Skin.Button(apply,"&Apply",true);footer.Controls.Add(apply,2,0);
            frame.Controls.Add(footer,0,1);CancelButton=cancel;
            apply.Click+=(s,e)=>{if(Problem()==""){Result=new Options {Checksum=hash.Text.Trim(),Compatibility=oldPc.Enabled&&oldPc.Checked,
                LocalName=local.Checked?name.Text.Trim():"",Password=local.Checked?secret.Text:""};DialogResult=DialogResult.OK;Close();}};
            local.CheckedChanged+=(s,e)=>{if(!local.Checked){name.Clear();secret.Clear();repeat.Clear();}UpdateFields();};
            oldPc.CheckedChanged+=(s,e)=>UpdateFields();
            foreach(TextBox field in new[]{name,secret,repeat,hash})field.TextChanged+=(s,e)=>UpdateFields();
            FormClosed+=(s,e)=>{secret.Clear();repeat.Clear();};
            Shown+=(s,e)=>UpdateFields();UpdateFields();
        }
        string Problem(){
            if(hash.Text.Trim()!=""&&!Regex.IsMatch(hash.Text.Trim(),@"\A[0-9a-fA-F]{64}\z"))return "Checksum must be 64 hex digits.";
            if(!local.Checked)return "";
            string n=name.Text.Trim(),p=secret.Text;
            if(!Regex.IsMatch(n,@"\A[A-Za-z0-9][A-Za-z0-9._-]{0,19}\z")||n.EndsWith(".",StringComparison.Ordinal)||Reserved.Contains(n))
                return "Enter a valid local account name.";
            int kinds=(Regex.IsMatch(p,"[A-Z]")?1:0)+(Regex.IsMatch(p,"[a-z]")?1:0)+(Regex.IsMatch(p,"[0-9]")?1:0)+(Regex.IsMatch(p,@"[^A-Za-z0-9 ]")?1:0);
            if(p.Length<12||p.Length>64||kinds<3||!Regex.IsMatch(p,@"\A[ -~]+\z")||(n.Length>=3&&p.IndexOf(n,StringComparison.OrdinalIgnoreCase)>=0))
                return "Use 12–64 characters and 3 types of characters.";
            if(!String.Equals(p,repeat.Text,StringComparison.Ordinal))return "The passwords do not match.";
            return "";
        }
        void UpdateFields(){
            content.SuspendLayout();
            try {
                for(int i=0;i<fields.Length;i++){
                    fields[i].Visible=local.Checked;
                    content.RowStyles[i+8].Height=local.Checked?(i%2==0?22:34)*(content.DeviceDpi/96f):0;
                }
                guidance.Visible=local.Checked;content.RowStyles[14].Height=local.Checked?36*(content.DeviceDpi/96f):0;
            }finally{content.ResumeLayout(true);}
            string problem=Problem();error.Text=problem;apply.Enabled=problem=="";
        }
    }

    sealed class ConfirmWindow : Form {
        readonly TextBox input=new TextBox();
        internal string Confirmation {get{return input.Text;}}
        internal ConfirmWindow(Dictionary<string,object> plan,string iso,bool readOnly) {
            int n=Data.I(plan,"number");
            Text=readOnly?"Destination details":"Erase the selected drive?";
            Font=new Font("Segoe UI",10F);AutoScaleMode=AutoScaleMode.Dpi;
            ClientSize=readOnly?new Size(590,485):new Size(590,305);MinimumSize=readOnly?new Size(475,390):new Size(475,290);
            StartPosition=FormStartPosition.CenterParent;MaximizeBox=false;MinimizeBox=false;ShowInTaskbar=false;
            BackColor=Skin.Surface;
            var layout=new TableLayoutPanel {Dock=DockStyle.Fill,ColumnCount=1,RowCount=6,Padding=new Padding(19),Margin=new Padding(0)};
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute,41));layout.RowStyles.Add(new RowStyle(SizeType.Absolute,43));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));layout.RowStyles.Add(new RowStyle(SizeType.Absolute,readOnly?0:26));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute,readOnly?0:36));layout.RowStyles.Add(new RowStyle(SizeType.Absolute,45));
            Controls.Add(layout);
            layout.Controls.Add(Skin.Label(readOnly?"What will be written":"Everything on this drive will be erased",16,true,readOnly?Skin.Ink:Skin.Red),0,0);
            var target=Skin.Label("Disk "+n.ToString(CultureInfo.InvariantCulture)+"  •  "+Data.S(plan,"model")+"  •  "+Data.Size(Data.L(plan,"bytes")),11,true);
            target.BackColor=readOnly?Skin.LightBlue:Skin.PaleRed;target.Padding=new Padding(8,0,0,0);layout.Controls.Add(target,0,1);
            string phrase=Flow.ErasePhrase(n);
            if(readOnly){
                var details=new TextBox{Multiline=true,ReadOnly=true,Dock=DockStyle.Fill,BackColor=Color.White,ScrollBars=ScrollBars.Vertical,AccessibleName="Verified destination details",Margin=new Padding(0,9,0,5)};
                var s=new StringBuilder();
                s.AppendLine(Data.S(plan,"mode"));s.AppendLine("File: "+iso);
                s.AppendLine("Edition: "+Data.S(plan,"edition"));
                string serial=Data.S(plan,"serial"),account=Data.S(plan,"localAccount"),hash=Data.S(plan,"isoSha256"),check=Data.S(plan,"compatibility");
                if(serial!="")s.AppendLine("Drive serial: "+serial);
                s.AppendLine("Compatibility: "+(check==""?"Standard Windows Setup":check));
                s.AppendLine("Account setup: "+(account==""?"Windows defaults":"Local account "+account+"; temporary password required at first sign-in"));
                if(hash!="")s.AppendLine("ISO SHA-256: "+hash);
                if(account!=""&&String.Equals(Data.S(plan,"usb"),"true",StringComparison.OrdinalIgnoreCase))
                    s.AppendLine("Keep this USB private. The answer file contains a recoverable temporary password.");
                s.AppendLine();s.AppendLine("Existing partitions:");
                bool any=false;
                foreach(var row in Data.Rows(plan,"partitions")){
                    string letter=Data.S(row,"letter").Trim('\0');
                    s.AppendLine(" • "+(letter==""?"No drive letter":letter+":")+"  |  "+Data.S(row,"type")+"  |  "+Data.Size(Data.L(row,"bytes")));any=true;
                }
                if(!any)s.AppendLine(" None");
                details.Text=s.ToString();layout.Controls.Add(details,0,2);
            }else{
                layout.Controls.Add(Skin.Label("Check the disk number and back up anything you want to keep.",10,false,Skin.Text),0,2);
                layout.Controls.Add(Skin.Label("Type "+phrase+" to continue.",10,true),0,3);
                Skin.Field(input,"Type "+phrase+" to approve erasing this drive");layout.Controls.Add(input,0,4);
            }
            var footer=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=3,RowCount=1,Margin=new Padding(0)};
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,99));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,readOnly?0:153));footer.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            var cancel=new Button{DialogResult=DialogResult.Cancel};
            Skin.Button(cancel,readOnly?"Close":"Cancel");footer.Controls.Add(cancel,1,0);CancelButton=cancel;
            if(!readOnly){
                var go=new Button();Skin.Button(go,"Erase and start",true,true);go.Enabled=false;
                footer.Controls.Add(go,2,0);
                input.TextChanged+=(s,e)=>go.Enabled=Flow.CorrectErase(input.Text,n);
                go.Click+=(s,e)=>{if(Flow.CorrectErase(input.Text,n)){DialogResult=DialogResult.OK;Close();}};
            }
            layout.Controls.Add(footer,0,5);Shown+=(s,e)=>{if(readOnly)cancel.Focus();else input.Focus();};
        }
    }
}
