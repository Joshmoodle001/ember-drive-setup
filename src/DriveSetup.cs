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
[assembly: AssemblyVersion("2.1.0.0")]
[assembly: AssemblyFileVersion("2.1.0.0")]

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
            return "Disk "+Number+"   "+Title+"   ("+Data.Size(Bytes)+", "+Bus+")"+(Blocked==""?"":" [locked]");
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

    sealed class SetupWindow : Form {
        readonly Color Ink=Color.FromArgb(25,42,62), Accent=Color.FromArgb(3,96,185), Subtle=Color.FromArgb(76,92,112),
            Paper=Color.FromArgb(246,248,252), Line=Color.FromArgb(214,224,236);
        readonly ComboBox devices=new ComboBox(), editions=new ComboBox();
        readonly TextBox source=new TextBox(), checksum=new TextBox(), localName=new TextBox(), password=new TextBox(), passwordAgain=new TextBox();
        readonly CheckBox compatibility=new CheckBox(), offlineAccount=new CheckBox();
        readonly Button browse=new Button(), refresh=new Button(), preview=new Button(), start=new Button(), close=new Button();
        readonly Label helper=new Label(), mode=new Label(), isoVersion=new Label(), message=new Label(), details=new Label(), optionNote=new Label(), accountNote=new Label(), optionValidation=new Label(), progressValue=new Label();
        readonly ProgressBar bar=new ProgressBar();
        readonly LinkLabel logLink=new LinkLabel();
        readonly ToolTip helpTips=new ToolTip();
        readonly List<Edition> allEditions=new List<Edition>();
        readonly int[] accountRowHeights={25,32,24,32,24,32};
        readonly Control[] accountFields=new Control[6];
        TableLayoutPanel optionsLayout;
        bool busy, quiet, refreshingOptions;
        bool accountExpanded=true;
        string isoPath="", logPath="";

        internal SetupWindow() {
            Text="Drive Setup | Windows 11";
            Icon=Icon.ExtractAssociatedIcon(Engine.AppPath);
            Font=new Font("Segoe UI",9F);
            AutoScaleMode=AutoScaleMode.Dpi;
            StartPosition=FormStartPosition.CenterScreen;
            ClientSize=new Size(700,750);
            MinimumSize=new Size(540,520);
            MaximizeBox=true;
            BackColor=Paper;
            ForeColor=Ink;

            var stack=new TableLayoutPanel { Dock=DockStyle.Fill, ColumnCount=1, RowCount=4, BackColor=Paper };
            stack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            stack.RowStyles.Add(new RowStyle(SizeType.Absolute,86));
            stack.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            stack.RowStyles.Add(new RowStyle(SizeType.Absolute,99));
            stack.RowStyles.Add(new RowStyle(SizeType.Absolute,63));
            Controls.Add(stack);
            var head=new Panel { Dock=DockStyle.Fill, BackColor=Ink, Margin=new Padding(0) };
            var name=new Label { Text="Drive Setup", AutoSize=true, Font=new Font("Segoe UI",23F,FontStyle.Bold), ForeColor=Color.White, Location=new Point(17,10) };
            var tag=new Label { Text="Windows 11  /  x64  /  UEFI", AutoSize=true, ForeColor=Color.FromArgb(198,217,239), Location=new Point(21,53) };
            head.Controls.Add(name); head.Controls.Add(tag); stack.Controls.Add(head,0,0);

            var viewport=new Panel { Dock=DockStyle.Fill, AutoScroll=true, Margin=new Padding(0), BackColor=Paper };
            var section=new TableLayoutPanel { Dock=DockStyle.Top, AutoSize=true, AutoSizeMode=AutoSizeMode.GrowAndShrink, ColumnCount=2, RowCount=24, Padding=new Padding(20,10,20,9), Margin=new Padding(0), TabStop=false };
            optionsLayout=section;
            section.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            section.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,115));
            foreach(int h in new []{23,31,30,23,31,24,24,30,28,23,31,26,26,33,27,27,25,32,24,32,24,32,48,28}) section.RowStyles.Add(new RowStyle(SizeType.Absolute,h));
            viewport.Controls.Add(section);
            stack.Controls.Add(viewport,0,1);

            AddWide(section, Heading("01   TARGET DRIVE"), 0);
            ConfigureCombo(devices); section.Controls.Add(devices,0,1);
            devices.AccessibleName="Target drive";
            devices.AccessibleDescription="Select a physical USB drive or a spare internal drive. The system disk, application disk, and source ISO disk are locked.";
            ConfigureButton(refresh,"&Refresh"); section.Controls.Add(refresh,1,1);
            ConfigureNote(helper,"Select the USB or internal drive you intend to erase."); AddWide(section,helper,2);

            AddWide(section,Heading("02   WINDOWS INSTALLATION IMAGE"),3);
            source.ReadOnly=true; source.Dock=DockStyle.Fill; source.Margin=new Padding(0,3,8,3); source.BackColor=Color.White;
            source.AccessibleName="Selected ISO path";
            source.Text="No Windows ISO selected";
            section.Controls.Add(source,0,4);
            ConfigureButton(browse,"Select &ISO"); section.Controls.Add(browse,1,4);
            ConfigureNote(isoVersion,"Choose an unmodified Microsoft Windows 11 x64 ISO."); AddWide(section,isoVersion,5);
            AddWide(section,Heading("Expected ISO SHA-256 (optional)"),6);
            ConfigureField(checksum,"Expected ISO SHA-256");
            checksum.MaxLength=256;
            AddWide(section,checksum,7);
            AddWide(section,SmallNote("Only use a checksum from your trusted source. An empty field skips the checksum comparison."),8);

            AddWide(section,Heading("03   EDITION AND OUTPUT"),9);
            ConfigureCombo(editions); AddWide(section,editions,10);
            editions.AccessibleName="Windows edition";
            ConfigureNote(mode,"USB creates bootable setup media. A spare internal drive receives Windows.");
            AddWide(section,mode,11);

            AddWide(section,Heading("04   SETUP OPTIONS"),12);
            ConfigureCheck(compatibility,"Allow the Windows Setup TPM 2.0 check to be skipped (USB only)");
            AddWide(section,compatibility,13);
            ConfigureNote(optionNote,"Use standard checks unless your target requires compatibility mode.");
            AddWide(section,optionNote,14);
            ConfigureCheck(offlineAccount,"Set up a new local account offline");
            offlineAccount.AccessibleDescription="Preconfigure one local administrator for a fresh install. The local password is still required to sign in.";
            AddWide(section,offlineAccount,15);
            ConfigureField(localName,"Local account name"); localName.MaxLength=32;
            ConfigureField(password,"Temporary local account password");
            password.UseSystemPasswordChar=true; password.MaxLength=128;
            ConfigureField(passwordAgain,"Confirm temporary local account password");
            passwordAgain.UseSystemPasswordChar=true; passwordAgain.MaxLength=128;
            accountFields[0]=Heading("Local account name"); accountFields[1]=localName;
            accountFields[2]=Heading("Temporary password"); accountFields[3]=password;
            accountFields[4]=Heading("Confirm temporary password"); accountFields[5]=passwordAgain;
            for(int i=0;i<accountFields.Length;i++) AddWide(section,accountFields[i],i+16);
            ConfigureNote(accountNote,""); AddWide(section,accountNote,22);
            ConfigureNote(optionValidation,""); optionValidation.ForeColor=Color.FromArgb(146,47,19); AddWide(section,optionValidation,23);

            // Keep progress and the erase controls visible at small sizes and high DPI.
            var statusArea=new TableLayoutPanel { Dock=DockStyle.Fill, BackColor=Paper, ColumnCount=2, RowCount=4, Padding=new Padding(20,4,20,3), Margin=new Padding(0), TabStop=false };
            statusArea.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            statusArea.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,55));
            statusArea.RowStyles.Add(new RowStyle(SizeType.Absolute,21));
            statusArea.RowStyles.Add(new RowStyle(SizeType.Absolute,24));
            statusArea.RowStyles.Add(new RowStyle(SizeType.Absolute,16));
            statusArea.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            AddWide(statusArea,Heading("05   PROGRESS"),0);
            message.Text="Detecting devices…"; message.AutoEllipsis=true; message.Dock=DockStyle.Fill; message.TextAlign=ContentAlignment.MiddleLeft; message.Margin=new Padding(0,0,7,0);
            message.AccessibleName="Current setup status"; statusArea.Controls.Add(message,0,1);
            progressValue.Dock=DockStyle.Fill; progressValue.TextAlign=ContentAlignment.MiddleRight; progressValue.AccessibleName="Progress percentage"; statusArea.Controls.Add(progressValue,1,1);
            bar.Style=ProgressBarStyle.Continuous; bar.AccessibleName="Setup progress"; bar.Dock=DockStyle.Fill; bar.Margin=new Padding(0,1,0,3); AddWide(statusArea,bar,2);
            ConfigureNote(details,"Preview makes no changes. Start still requires a separate erase confirmation.");
            AddWide(statusArea,details,3);
            stack.Controls.Add(statusArea,0,2);

            helpTips.SetToolTip(compatibility,"Opt-in for fresh installations booted from this USB. No change to this PC’s firmware or running Windows. Unsupported configurations are not guaranteed updates.");
            helpTips.SetToolTip(checksum,"Enter exactly 64 hexadecimal digits to compare the local ISO against a SHA-256 you obtained independently.");
            helpTips.SetToolTip(password,"Use a unique temporary password. Do not reuse an existing password.");
            helpTips.SetToolTip(start,"Recheck the drive and show the explicit erase confirmation.");
            helpTips.SetToolTip(preview,"Review the exact drive, partitions, ISO, edition, and setup options without erasing anything.");

            var foot=new TableLayoutPanel { Dock=DockStyle.Fill, BackColor=Color.White, ColumnCount=4, RowCount=1, Padding=new Padding(20,11,20,11), Margin=new Padding(0) };
            foot.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            for(int i=0;i<3;i++) foot.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,100));
            stack.Controls.Add(foot,0,3);
            logLink.Text="Open logs"; logLink.Dock=DockStyle.Fill; logLink.TextAlign=ContentAlignment.MiddleLeft; logLink.LinkColor=Accent; logLink.Visible=false;
            foot.Controls.Add(logLink,0,0);
            ConfigureButton(preview,"&Preview"); foot.Controls.Add(preview,1,0);
            ConfigureButton(start,"&Start"); start.FlatStyle=FlatStyle.Flat; start.FlatAppearance.BorderColor=Accent; start.ForeColor=Color.White; start.BackColor=Accent; foot.Controls.Add(start,2,0);
            ConfigureButton(close,"&Close"); foot.Controls.Add(close,3,0);

            refresh.Click += async (s,e) => await RefreshDevices(true);
            browse.Click += async (s,e) => await BrowseIso();
            devices.SelectedIndexChanged += (s,e) => { if(!quiet) { PopulateEditions(); UpdateControls(); } };
            editions.SelectedIndexChanged += (s,e) => UpdateControls();
            compatibility.CheckedChanged += (s,e) => UpdateControls();
            offlineAccount.CheckedChanged += (s,e) => {
                if(!offlineAccount.Checked) { localName.Clear(); ClearPasswords(); }
                UpdateControls();
            };
            foreach(var field in new []{checksum,localName,password,passwordAgain}) field.TextChanged += (s,e) => UpdateControls();
            preview.Click += async (s,e) => await Review(false);
            start.Click += async (s,e) => await Review(true);
            close.Click += (s,e) => Close();
            Shown += async (s,e) => await RefreshDevices(false);
            FormClosing += (s,e) => { if(busy && e.CloseReason==CloseReason.UserClosing) { e.Cancel=true; System.Media.SystemSounds.Beep.Play(); } };
            logLink.LinkClicked += (s,e) => {
                if(Directory.Exists(logPath)) Process.Start(new ProcessStartInfo { FileName=logPath, UseShellExecute=true });
            };
            UpdateControls();
        }

        Label Heading(string text) {
            return new Label { Text=text, Font=new Font("Segoe UI",9F,FontStyle.Bold), Dock=DockStyle.Fill, TextAlign=ContentAlignment.MiddleLeft, Margin=new Padding(0) };
        }
        void ConfigureNote(Label label,string text) {
            label.Text=text; label.ForeColor=Subtle; label.Dock=DockStyle.Fill; label.AutoEllipsis=true; label.Margin=new Padding(0);
        }
        Label SmallNote(string text) {
            var label=new Label(); ConfigureNote(label,text); return label;
        }
        void ConfigureField(TextBox field,string name) {
            field.Dock=DockStyle.Fill; field.Margin=new Padding(0,2,0,4); field.AccessibleName=name;
        }
        void ConfigureCheck(CheckBox box,string text) {
            box.Text=text; box.Dock=DockStyle.Fill; box.Margin=new Padding(0); box.TextAlign=ContentAlignment.MiddleLeft; box.AccessibleName=text;
        }
        void ConfigureCombo(ComboBox box) {
            box.DropDownStyle=ComboBoxStyle.DropDownList; box.Dock=DockStyle.Fill; box.Margin=new Padding(0,2,8,2); box.IntegralHeight=false; box.DropDownHeight=225;
        }
        void ConfigureButton(Button button,string text) { button.Text=text; button.Dock=DockStyle.Fill; button.Margin=new Padding(3,1,0,1); }
        static void AddWide(TableLayoutPanel t,Control c,int row) { t.Controls.Add(c,0,row); t.SetColumnSpan(c,2); }
        Device SelectedDevice { get { return devices.SelectedItem as Device; } }
        Edition SelectedEdition { get { return editions.SelectedItem as Edition; } }
        static readonly HashSet<string> ReservedLocalNames=new HashSet<string>(new []{
            "Administrator","Administrators","Guest","Guests","DefaultAccount","WDAGUtilityAccount","defaultuser0","SYSTEM","Users","None","Everyone","LocalService","NetworkService","Support_388945a0","Default","Public"
        },StringComparer.OrdinalIgnoreCase);

        void ClearPasswords() { password.Clear(); passwordAgain.Clear(); }
        void ShowAccountFields(bool expanded) {
            if(accountExpanded==expanded) return;
            accountExpanded=expanded;
            optionsLayout.SuspendLayout();
            try {
                for(int i=0;i<accountRowHeights.Length;i++) {
                    var row=i+16;
                    accountFields[i].Visible=expanded;
                    // Re-expanding rows uses the current monitor DPI, including after window moves.
                    optionsLayout.RowStyles[row].Height=expanded?accountRowHeights[i]*(optionsLayout.DeviceDpi/96f):0;
                }
            } finally { optionsLayout.ResumeLayout(true); }
        }
        string OptionsError() {
            string hash=checksum.Text.Trim();
            if(hash!="" && !Regex.IsMatch(hash,@"\A[0-9A-Fa-f]{64}\z")) return "The expected ISO SHA-256 must be exactly 64 hex digits.";
            if(!offlineAccount.Checked) return "";
            string name=localName.Text.Trim();
            if(!Regex.IsMatch(name,@"\A[A-Za-z0-9][A-Za-z0-9._-]{0,19}\z") || name.EndsWith(".",StringComparison.Ordinal) || ReservedLocalNames.Contains(name))
                return "Enter a non-reserved account name (1–20 letters, digits, dots, underscores or hyphens).";
            string secret=password.Text;
            int kinds=(Regex.IsMatch(secret,"[A-Z]")?1:0)+(Regex.IsMatch(secret,"[a-z]")?1:0)+(Regex.IsMatch(secret,"[0-9]")?1:0)+(Regex.IsMatch(secret,@"[^A-Za-z0-9 ]")?1:0);
            if(secret.Length<12 || secret.Length>64 || kinds<3 || !Regex.IsMatch(secret,@"\A[ -~]+\z") || NotDistinct(secret,name))
                return "Use 12–64 printable characters and three of: uppercase, lowercase, number, symbol. Do not include the account name.";
            if(!String.Equals(secret,passwordAgain.Text,StringComparison.Ordinal)) return "The temporary passwords do not match.";
            return "";
        }
        static bool NotDistinct(string secret,string name) {
            return name.Length>=3 && secret.IndexOf(name,StringComparison.OrdinalIgnoreCase)>=0;
        }
        void UpdateControls() {
            if(refreshingOptions) return;
            refreshingOptions=true;
            try {
                var d=SelectedDevice;
                bool target=d!=null && d.Blocked=="";
                bool usb=target && d.Usb;
                if(!usb && compatibility.Checked) compatibility.Checked=false;
                compatibility.Enabled=!busy && usb;
                offlineAccount.Enabled=!busy;
                ShowAccountFields(offlineAccount.Checked);
                localName.Enabled=password.Enabled=passwordAgain.Enabled=!busy && offlineAccount.Checked;
                checksum.Enabled=!busy;
                browse.Enabled=!busy; refresh.Enabled=!busy; devices.Enabled=!busy; close.Enabled=!busy;
                editions.Enabled=!busy && allEditions.Count>0;
                string error=OptionsError();
                preview.Enabled=start.Enabled=!busy && target && SelectedEdition!=null && isoPath.Length>0 && error=="";
                optionValidation.Text=error;
                if(d==null) {
                    helper.Text="Select the USB or internal drive you intend to erase.";
                    mode.Text="USB creates bootable setup media. A spare internal drive receives Windows.";
                } else {
                    helper.Text=d.Blocked!=""?d.Blocked:"Serial: "+(d.Serial!=""?d.Serial:"device identity verified")+"   |   Entire physical disk selected";
                    mode.Text=d.Usb?"Bootable setup USB  •  GPT / UEFI  •  FAT32":"Direct installation to spare drive  •  GPT / UEFI  •  NTFS";
                }
                optionNote.Text=compatibility.Checked?"This target may be unsupported; updates are not guaranteed. No changes to the running PC.":"Use standard checks. The optional compatibility step is available only for a setup USB.";
                accountNote.Text=!offlineAccount.Checked?"Default Windows setup. Select offline setup only for a fresh Windows installation.":
                    usb?"The USB answer file contains a recoverable password. Keep the USB private; remove the file after setup and change the temporary password.":
                    "This sets up a local administrator. Keep the destination drive private until first boot; sign in once with your temporary password, then change it.";
                helpTips.SetToolTip(helper,helper.Text);
                helpTips.SetToolTip(mode,mode.Text);
                helpTips.SetToolTip(accountNote,accountNote.Text);
                helpTips.SetToolTip(optionValidation,optionValidation.Text);
            } finally { refreshingOptions=false; }
        }
        void PopulateEditions() {
            int? oldIndex=SelectedEdition==null?(int?)null:SelectedEdition.Index;
            var d=SelectedDevice;
            editions.BeginUpdate();
            editions.Items.Clear();
            if(d!=null && d.Usb && allEditions.Count>0) editions.Items.Add(new Edition(0,"All editions (choose later in Windows Setup)"));
            foreach(var x in allEditions) editions.Items.Add(x);
            if(editions.Items.Count==0) editions.SelectedIndex=-1;
            else {
                int keep=-1;
                for(int i=0;i<editions.Items.Count;i++) if(((Edition)editions.Items[i]).Index==oldIndex) keep=i;
                editions.SelectedIndex=keep>=0?keep:(d!=null && d.Usb?0:editions.Items.Count==1?0:-1);
            }
            editions.EndUpdate();
        }
        Dictionary<string,object> Request(string action,int? number=null,string key="",int index=0,string confirmation="",string digest="") {
            bool configure=action=="plan" || action=="run";
            var device=SelectedDevice;
            return new Dictionary<string,object>{{"action",action},{"appPath",Engine.AppPath},{"iso",isoPath},
                {"number",number??-1},{"key",key},{"index",index},{"confirmation",confirmation},{"digest",digest},
                {"skipTpm", configure && device!=null && device.Usb && compatibility.Checked},
                {"localName", configure && offlineAccount.Checked?localName.Text.Trim():""},
                {"localPassword", configure && offlineAccount.Checked?password.Text:""},
                {"expectedSha256", configure?checksum.Text.Trim():""}};
        }
        void Phase(string text,int percent) {
            if(IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke(new Action(() => { if(busy) SetProgress(text,percent); })); }
            catch(InvalidOperationException) { }
        }
        void SetProgress(string text,int pct) {
            message.Text=text;
            helpTips.SetToolTip(message,text);
            bar.Style=pct<0 ? ProgressBarStyle.Marquee:ProgressBarStyle.Continuous;
            if(pct>=0) bar.Value=Math.Max(0,Math.Min(100,pct));
            progressValue.Text=pct<0?"":bar.Value.ToString(CultureInfo.CurrentCulture)+"%";
        }
        void SetBusy(bool value) { busy=value; UpdateControls(); }
        void Logs(string path) {
            logPath=path;
            logLink.Visible=!String.IsNullOrEmpty(path);
        }
        void Error(Exception e) {
            var w=e as WorkerError;
            if(w!=null && w.LogPath!="") Logs(w.LogPath);
            SetProgress("Stopped. Review the message before trying again.",0);
            string messageText=e.Message;
            if(password.Text!="") messageText=messageText.Replace(password.Text,"[password hidden]");
            MessageBox.Show(this,messageText,"Drive Setup",MessageBoxButtons.OK,MessageBoxIcon.Warning);
        }
        async Task RefreshDevices(bool keep) {
            if(busy) return;
            SetBusy(true); SetProgress("Detecting physical drives…",-1);
            var old=keep?SelectedDevice:null;
            try {
                var res=await Engine.Request(Request("devices"),Phase);
                quiet=true; devices.BeginUpdate(); devices.Items.Clear();
                int select=-1, eligible=0;
                foreach(var row in Data.Rows(res,"devices")) {
                    var d=new Device(row);
                    if(d.Blocked=="") eligible++;
                    if(old!=null && old.Key==d.Key) select=devices.Items.Count;
                    devices.Items.Add(d);
                }
                devices.SelectedIndex=select; devices.EndUpdate(); quiet=false; PopulateEditions();
                SetProgress(eligible>0 ? eligible+" eligible target"+(eligible==1?"":"s")+". Choose a device and ISO." : "No eligible targets. Check the locked devices or plug in a spare.",0);
            } catch(Exception ex) { quiet=false; Error(ex); }
            finally { SetBusy(false); }
        }
        async Task BrowseIso() {
            if(busy) return;
            using(var dlg=new OpenFileDialog { Title="Select Windows 11 ISO", Filter="Windows ISO (*.iso)|*.iso", CheckFileExists=true, Multiselect=false, RestoreDirectory=true }) {
                string initial=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Downloads");
                if(Directory.Exists(initial)) dlg.InitialDirectory=initial;
                if(dlg.ShowDialog(this)!=DialogResult.OK) return;
                SetBusy(true); SetProgress("Reading editions in the ISO…",-1);
                isoPath=dlg.FileName; source.Text=isoPath; checksum.Clear(); allEditions.Clear(); PopulateEditions();
                try {
                    var res=await Engine.Request(Request("inspect"),Phase);
                    isoVersion.Text="Windows 11 x64  •  build "+Data.S(res,"version");
                    foreach(var row in Data.Rows(res,"editions")) allEditions.Add(new Edition(Data.I(row,"index"),Data.S(row,"name")));
                    PopulateEditions(); SetProgress("ISO loaded. Review the selected drive and edition.",0);
                } catch(Exception ex) {
                    isoPath=""; source.Text="No usable Windows ISO selected"; isoVersion.Text="Choose an unmodified Windows 11 x64 ISO."; Error(ex);
                } finally { SetBusy(false); }
            }
            if(isoPath.Length>0) await RefreshDevices(true);
        }
        async Task Review(bool install) {
            var d=SelectedDevice; var ed=SelectedEdition;
            if(busy || d==null || ed==null || isoPath=="" || d.Blocked!="" || OptionsError()!="") return;
            SetBusy(true); SetProgress("Verifying the drive, ISO, edition and setup options…",-1);
            bool attemptedWrite=false;
            try {
                var plan=await Engine.Request(Request("plan",d.Number,d.Key,ed.Index),Phase);
                using(var dialog=new ReviewWindow(plan,install,isoPath)) {
                    SetProgress("Plan verified. No data has been erased.",0);
                    if(dialog.ShowDialog(this)!=DialogResult.OK || !install) return;
                    attemptedWrite=true;
                    SetProgress("Rechecking your selected drive before writing…",-1);
                    var result=await Engine.Request(Request("run",d.Number,d.Key,ed.Index,dialog.Confirmation,Data.S(plan,"digest")),Phase);
                    Logs(Data.S(result,"log"));
                    SetProgress(Data.S(result,"message"),100);
                    details.Text=Data.S(result,"detail");
                    helpTips.SetToolTip(details,details.Text);
                    string caution=Data.S(result,"warning");
                    MessageBox.Show(this,details.Text+(caution==""?"":"\n\n"+caution),message.Text,MessageBoxButtons.OK,caution==""?MessageBoxIcon.Information:MessageBoxIcon.Warning);
                    devices.SelectedIndex=-1;
                }
            } catch(Exception ex) { Error(ex); }
            finally { if(attemptedWrite) ClearPasswords(); SetBusy(false); }
        }
    }

    sealed class ReviewWindow : Form {
        readonly TextBox input=new TextBox();
        readonly Button execute=new Button();
        internal string Confirmation { get { return input.Text; } }
        internal ReviewWindow(Dictionary<string,object> plan,bool destructive,string isoPath) {
            Text=destructive?"Confirm erase":"Review installation plan";
            Font=new Font("Segoe UI",9F);
            AutoScaleMode=AutoScaleMode.Dpi;
            ClientSize=new Size(635,530);
            MinimumSize=new Size(475,400);
            StartPosition=FormStartPosition.CenterParent; ShowInTaskbar=false;
            MaximizeBox=false; MinimizeBox=false;
            var body=new TableLayoutPanel { Dock=DockStyle.Fill, ColumnCount=1, RowCount=5, Padding=new Padding(15) };
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            body.RowStyles.Add(new RowStyle(SizeType.Absolute,40));
            body.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            body.RowStyles.Add(new RowStyle(SizeType.Absolute,29));
            body.RowStyles.Add(new RowStyle(SizeType.Absolute,33));
            body.RowStyles.Add(new RowStyle(SizeType.Absolute,42));
            Controls.Add(body);
            var headline=new Label { Text=destructive?"All data on this drive will be erased":"Nothing has been erased",
                Font=new Font("Segoe UI",13F,FontStyle.Bold), ForeColor=destructive?Color.DarkRed:Color.FromArgb(19,62,104),Dock=DockStyle.Fill };
            body.Controls.Add(headline,0,0);
            int n=Data.I(plan,"number");
            var summary=new StringBuilder();
            summary.AppendLine("Disk "+n+"  |  "+Data.S(plan,"model")+"  |  "+Data.Size(Data.L(plan,"bytes")));
            if(Data.S(plan,"serial")!="") summary.AppendLine("Serial: "+Data.S(plan,"serial"));
            summary.AppendLine(Data.S(plan,"mode"));
            summary.AppendLine("ISO: "+isoPath);
            summary.AppendLine("Edition: "+Data.S(plan,"edition"));
            string check=Data.S(plan,"compatibility");
            string account=Data.S(plan,"localAccount");
            string hash=Data.S(plan,"isoSha256");
            summary.AppendLine("Compatibility: "+(check==""?"Standard Windows Setup checks":check));
            if(check.IndexOf("bypass",StringComparison.OrdinalIgnoreCase)>=0)
                summary.AppendLine("Windows on unsupported hardware is not guaranteed support or updates.");
            summary.AppendLine("Account setup: "+(account==""?"Windows defaults":account+" (local; temporary password needed for first sign-in)"));
            summary.AppendLine("ISO SHA-256: "+(hash==""?"Not compared":hash));
            if(account!="" && String.Equals(Data.S(plan,"usb"),"true",StringComparison.OrdinalIgnoreCase))
                summary.AppendLine("Protect this USB: setup media contains a recoverable temporary password. Remove the answer file after use.");
            summary.AppendLine(); summary.AppendLine("Existing partitions:");
            bool something=false;
            foreach(var row in Data.Rows(plan,"partitions")) {
                string letter=Data.S(row,"letter").Trim('\0');
                summary.AppendLine("    "+Data.I(row,"number")+".  "+(letter==""?"No drive letter":letter+":")+"  |  "+Data.S(row,"type")+"  |  "+Data.Size(Data.L(row,"bytes")));
                something=true;
            }
            if(!something) summary.AppendLine("    None");
            var info=new TextBox {Text=summary.ToString(),Multiline=true,ReadOnly=true,BackColor=Color.White,Dock=DockStyle.Fill,ScrollBars=ScrollBars.Vertical,AccessibleName="Verified target disk, Windows setup options, and current partitions"};
            body.Controls.Add(info,0,1);
            string required="ERASE DISK "+n;
            var prompt=new Label { Text=destructive?"Back up this disk. To continue, type: "+required:"Close this preview to return without writing.",TextAlign=ContentAlignment.BottomLeft,Dock=DockStyle.Fill };
            body.Controls.Add(prompt,0,2);
            input.Dock=DockStyle.Fill; input.AccessibleName="Type "+required+" to approve erasing the selected drive"; input.Visible=destructive; input.Margin=new Padding(0,4,0,0); body.Controls.Add(input,0,3);
            var buttons=new FlowLayoutPanel { FlowDirection=FlowDirection.RightToLeft,Dock=DockStyle.Fill,Margin=new Padding(0),WrapContents=false };
            var cancel=new Button { Text=destructive?"Cancel":"Close",Width=88,Height=30,DialogResult=DialogResult.Cancel,Margin=new Padding(5,7,0,0) };
            buttons.Controls.Add(cancel);
            CancelButton=cancel;
            execute.Text="Erase and start"; execute.Width=123; execute.Height=30; execute.Margin=new Padding(5,7,0,0); execute.Enabled=false;
            if(destructive) {
                buttons.Controls.Add(execute);
                input.TextChanged += (s,e) => execute.Enabled=String.Equals(input.Text,required,StringComparison.Ordinal);
                execute.Click += (s,e) => { if(String.Equals(input.Text,required,StringComparison.Ordinal)) { DialogResult=DialogResult.OK; Close(); } };
            }
            body.Controls.Add(buttons,0,4);
            Shown += (s,e) => { if(destructive) input.Focus(); else cancel.Focus(); };
        }
    }
}

