// 视频转换工具 - 绿色版
// 编译：.NET Framework 4.x，WinForms，调用同目录 ffmpeg.exe
// C# 5 兼容写法，避免依赖 Roslyn 专属语法
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace VideoConverter
{
    public enum SourceMode { Keep, Delete, Replace }
    public enum ItemState { Pending, Running, Paused, Done, Failed, Skipped, Aborted }

    public class Preset
    {
        public string Name;
        public string Ext;
        public string VideoEncoder;
        public string AudioEncoder;
        public string VideoArgs;
        public string AudioArgs;

        public Preset(string name, string ext, string vEnc, string aEnc, string vArgs, string aArgs)
        {
            Name = name; Ext = ext; VideoEncoder = vEnc; AudioEncoder = aEnc;
            VideoArgs = vArgs; AudioArgs = aArgs;
        }
        public override string ToString() { return Name; }
    }

    public static class PresetList
    {
        public static List<Preset> All()
        {
            return new List<Preset>()
            {
                new Preset("MP4 · H.264 + AAC", "mp4", "libx264", "aac",
                    "-crf 23 -preset veryfast -pix_fmt yuv420p", "-b:a 128k"),
                new Preset("TS · H.264 + AAC", "ts", "libx264", "aac",
                    "-crf 23 -preset veryfast -pix_fmt yuv420p", "-b:a 128k"),
                new Preset("WebM · VP9 + Opus", "webm", "libvpx-vp9", "libopus",
                    "-crf 30 -speed 6 -row-mt 1", "-b:a 96k"),
                new Preset("WebM · AV1 + Opus", "webm", "libaom-av1", "libopus",
                    "-crf 32 -cpu-used 8 -row-mt 1 -tiles 2x2", "-b:a 96k"),
                new Preset("MKV · HEVC + AAC", "mkv", "libx265", "aac",
                    "-crf 28 -preset veryfast", "-b:a 128k"),
                new Preset("AVI · MPEG-4 + MP3", "avi", "mpeg4", "libmp3lame",
                    "-q:v 5", "-b:a 128k"),
                new Preset("MOV · ProRes + PCM", "mov", "prores_ks", "pcm_s16le",
                    "-profile:v 3 -vendor apl0 -pix_fmt yuv422p10le", ""),
            };
        }

        public static Preset Find(string text)
        {
            List<Preset> all = All();
            foreach (Preset p in all) { if (p.Name == text) return p; }
            int idx;
            if (int.TryParse(text, out idx) && idx >= 0 && idx < all.Count) return all[idx];
            return all[0];
        }
    }

    public class MediaInfo
    {
        public string Video = "";
        public string Audio = "";
        public double DurationSec = 0;
    }

    public static class CodecMap
    {
        private static Dictionary<string, string[]> VideoRules()
        {
            Dictionary<string, string[]> d = new Dictionary<string, string[]>();
            d["libx264"] = new string[] { "h264" };
            d["libx265"] = new string[] { "hevc", "h265" };
            d["libvpx-vp9"] = new string[] { "vp9" };
            d["libaom-av1"] = new string[] { "av1" };
            d["libvpx"] = new string[] { "vp8" };
            d["mpeg4"] = new string[] { "mpeg4", "xvid", "msmpeg4v3", "msmpeg4" };
            d["prores_ks"] = new string[] { "prores" };
            d["ffv1"] = new string[] { "ffv1" };
            d["jpeg2000"] = new string[] { "jpeg2000" };
            return d;
        }

        private static Dictionary<string, string[]> AudioRules()
        {
            Dictionary<string, string[]> d = new Dictionary<string, string[]>();
            d["aac"] = new string[] { "aac" };
            d["libopus"] = new string[] { "opus" };
            d["libmp3lame"] = new string[] { "mp3" };
            d["libvorbis"] = new string[] { "vorbis" };
            d["pcm_s16le"] = new string[] { "pcm_s16le", "pcm_s24le", "pcm_s16le_planar", "pcm_s24le_planar" };
            d["flac"] = new string[] { "flac" };
            return d;
        }

        public static bool VideoMatch(string encoder, string srcCodec)
        {
            if (string.IsNullOrEmpty(srcCodec)) return false;
            Dictionary<string, string[]> d = VideoRules();
            string[] list;
            if (d.TryGetValue(encoder, out list))
            {
                foreach (string s in list) { if (s == srcCodec) return true; }
                return false;
            }
            return encoder == srcCodec;
        }

        public static bool AudioMatch(string encoder, string srcCodec)
        {
            if (string.IsNullOrEmpty(srcCodec)) return false;
            Dictionary<string, string[]> d = AudioRules();
            string[] list;
            if (d.TryGetValue(encoder, out list))
            {
                foreach (string s in list) { if (s == srcCodec) return true; }
                return false;
            }
            return encoder == srcCodec;
        }
    }

    public class QueueItem
    {
        public string Source = "";
        public string Output = "";
        public string WorkPath = "";
        public string RelPath = "";
        public ItemState State = ItemState.Pending;
        public double Progress = 0;
        public string Detail = "";
        public MediaInfo Info;
    }

    public class Engine
    {
        public string Ffmpeg;
        public Action<Process> AttachCallback;

        public Engine(string ffmpeg) { Ffmpeg = ffmpeg; }

        public static string Quote(string p)
        {
            return "\"" + p.Replace("\"", "\\\"") + "\"";
        }

        public MediaInfo Probe(string path)
        {
            MediaInfo info = new MediaInfo();
            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = Ffmpeg;
            psi.Arguments = "-hide_banner -i " + Quote(path);
            psi.RedirectStandardError = true;
            psi.RedirectStandardOutput = true;
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.StandardErrorEncoding = Encoding.UTF8;
            StringBuilder sb = new StringBuilder();
            using (Process p = Process.Start(psi))
            {
                string err = p.StandardError.ReadToEnd();
                p.WaitForExit(8000);
                sb.Append(err);
            }
            string text = sb.ToString();
            Match mDur = Regex.Match(text, "Duration: (\\d+):(\\d+):(\\d+\\.\\d+)");
            if (mDur.Success)
            {
                info.DurationSec = int.Parse(mDur.Groups[1].Value) * 3600
                    + int.Parse(mDur.Groups[2].Value) * 60
                    + double.Parse(mDur.Groups[3].Value);
            }
            Match mV = Regex.Match(text, "Video:\\s+([a-zA-Z0-9_]+)");
            if (mV.Success) info.Video = mV.Groups[1].Value;
            Match mA = Regex.Match(text, "Audio:\\s+([a-zA-Z0-9_]+)");
            if (mA.Success) info.Audio = mA.Groups[1].Value;
            return info;
        }

        public bool Plan(Preset preset, QueueItem item, out bool vMatch, out bool aMatch, out string action)
        {
            vMatch = CodecMap.VideoMatch(preset.VideoEncoder, item.Info.Video);
            aMatch = CodecMap.AudioMatch(preset.AudioEncoder, item.Info.Audio);
            string srcExt = Path.GetExtension(item.Source).TrimStart('.').ToLower();
            if (srcExt == preset.Ext && vMatch && aMatch)
            {
                action = "跳过：已是目标格式";
                return false;
            }
            if (vMatch && aMatch) action = "纯重封装（音视频流直接复制）";
            else if (vMatch) action = "仅转音频（视频流复制）";
            else action = "完整转码";
            return true;
        }

        public List<string> BuildArgs(Preset preset, QueueItem item, bool vMatch, bool aMatch)
        {
            List<string> args = new List<string>();
            args.Add("-hide_banner");
            args.Add("-y");
            args.Add("-i");
            args.Add(Quote(item.Source));
            if (vMatch && aMatch)
            {
                args.Add("-c");
                args.Add("copy");
            }
            else
            {
                if (vMatch)
                {
                    args.Add("-c:v"); args.Add("copy");
                }
                else
                {
                    args.Add("-c:v"); args.Add(preset.VideoEncoder);
                    if (!string.IsNullOrEmpty(preset.VideoArgs))
                        args.AddRange(preset.VideoArgs.Split(' '));
                }
                if (aMatch)
                {
                    args.Add("-c:a"); args.Add("copy");
                }
                else
                {
                    args.Add("-c:a"); args.Add(preset.AudioEncoder);
                    if (!string.IsNullOrEmpty(preset.AudioArgs))
                        args.AddRange(preset.AudioArgs.Split(' '));
                }
            }
            args.Add(Quote(item.WorkPath));
            return args;
        }

        // 同步执行一条转换；progress 回调 0-100；isStopped 返回 true 即中止；procHandle 用于暂停/继续
        public bool Run(QueueItem item, Preset preset, bool vMatch, bool aMatch,
            Action<double> progress, Func<bool> isStopped, out Process procHandle)
        {
            procHandle = null;
            List<string> args = BuildArgs(preset, item, vMatch, aMatch);
            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = Ffmpeg;
            psi.Arguments = string.Join(" ", args.ToArray());
            psi.RedirectStandardError = true;
            psi.RedirectStandardOutput = true;
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.StandardErrorEncoding = Encoding.UTF8;

            using (Process p = new Process())
            {
                procHandle = p;
                if (AttachCallback != null) AttachCallback(p);
                p.StartInfo = psi;
                double dur = item.Info != null ? item.Info.DurationSec : 0;
                p.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e)
                {
                    if (e.Data == null) return;
                    Match m = Regex.Match(e.Data, "time=(\\d+):(\\d+):(\\d+\\.\\d+)");
                    if (m.Success && dur > 0.1)
                    {
                        double sec = int.Parse(m.Groups[1].Value) * 3600
                            + int.Parse(m.Groups[2].Value) * 60
                            + double.Parse(m.Groups[3].Value);
                        double pc = sec / dur * 100.0;
                        if (pc > 100) pc = 100;
                        progress(pc);
                    }
                };
                p.Start();
                p.BeginErrorReadLine();
                while (!p.HasExited)
                {
                    if (isStopped())
                    {
                        try { p.Kill(); } catch { }
                        return false;
                    }
                    Thread.Sleep(150);
                }
                p.WaitForExit();
                bool done = p.ExitCode == 0;
                if (done) progress(100.0);
                return done;
            }
        }
    }

    internal static class NativeMethods
    {
        [System.Runtime.InteropServices.DllImport("ntdll.dll")]
        internal static extern int NtSuspendProcess(IntPtr hProcess);
        [System.Runtime.InteropServices.DllImport("ntdll.dll")]
        internal static extern int NtResumeProcess(IntPtr hProcess);
    }

    public class MainForm : Form
    {
        private ListView list;
        private Button btnAddFile, btnAddDir, btnRemove, btnClear;
        private CheckBox chkRecursive;
        private ComboBox cboPreset;
        private RadioButton radKeep, radDelete, radReplace;
        private TextBox txtOutDir;
        private Button btnBrowseOut;
        private Button btnStart, btnPause, btnResume, btnStop;
        private ProgressBar overall;
        private Label lblCount;
        private TextBox logBox;

        private List<QueueItem> items = new List<QueueItem>();
        private Dictionary<QueueItem, ListViewItem> rowMap = new Dictionary<QueueItem, ListViewItem>();
        private Engine engine;
        private Thread worker;
        private volatile bool stopFlag;
        private Process currentProcess;
        private bool suspended;

        private static readonly string[] VideoExt = new string[]
        {".mp4", ".mov", ".m4v", ".mkv", ".webm", ".ts", ".m2ts", ".flv", ".ogv",
          ".avi", ".mxf", ".3gp", ".rmvb", ".rm", ".mpg", ".mpeg", ".vob", ".wmv", ".asf" };

        public MainForm()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string ff = Path.Combine(baseDir, "ffmpeg.exe");
            if (!File.Exists(ff)) ff = "ffmpeg.exe";
            engine = new Engine(ff);
            engine.AttachCallback = AttachProcess;
            InitUi();
        }

        private void InitUi()
        {
            Text = "视频转换工具（绿色版）";
            Width = 980; Height = 720;
            StartPosition = FormStartPosition.CenterScreen;
            MinimumSize = new Size(860, 620);
            Font = new Font("Microsoft YaHei", 9F);

            // 顶部按钮区
            Panel top = new Panel();
            top.Dock = DockStyle.Top; top.Height = 38; top.Padding = new Padding(8, 6, 8, 4);
            btnAddFile = MakeButton("添加文件", BtnAddFile_Click);
            btnAddDir = MakeButton("添加目录", BtnAddDir_Click);
            chkRecursive = new CheckBox(); chkRecursive.Text = "包含子目录"; chkRecursive.Checked = true;
            chkRecursive.Left = 220; chkRecursive.Top = 8;
            btnRemove = MakeButton("移除选中", BtnRemove_Click);
            btnClear = MakeButton("清空列表", BtnClear_Click);
            top.Controls.Add(btnAddFile); top.Controls.Add(btnAddDir); top.Controls.Add(chkRecursive);
            top.Controls.Add(btnRemove); top.Controls.Add(btnClear);
            ArrangeTopButtons(top);
            Controls.Add(top);

            // 队列列表
            list = new ListView();
            list.Dock = DockStyle.Top; list.Height = 280;
            list.View = View.Details; list.FullRowSelect = true; list.GridLines = true;
            list.Columns.Add("状态", 80);
            list.Columns.Add("文件", 170);
            list.Columns.Add("源路径", 280);
            list.Columns.Add("目标路径", 280);
            list.Columns.Add("进度", 70);
            list.Columns.Add("加速方式", 190);
            Controls.Add(list);

            // 选项区
            GroupBox opt = new GroupBox();
            opt.Dock = DockStyle.Top; opt.Height = 132; opt.Text = "转换设置";
            opt.Padding = new Padding(10, 18, 10, 6);

            Label lblPreset = new Label(); lblPreset.Text = "目标格式："; lblPreset.Left = 12; lblPreset.Top = 26; lblPreset.Width = 70;
            cboPreset = new ComboBox(); cboPreset.Left = 88; cboPreset.Top = 22; cboPreset.Width = 260; cboPreset.DropDownStyle = ComboBoxStyle.DropDownList;
            foreach (Preset p in PresetList.All()) cboPreset.Items.Add(p.Name);
            cboPreset.SelectedIndex = 0;

            radKeep = new RadioButton(); radKeep.Text = "保留源文件"; radKeep.Left = 380; radKeep.Top = 24; radKeep.Width = 110; radKeep.Checked = true;
            radDelete = new RadioButton(); radDelete.Text = "转换后删除源文件"; radDelete.Left = 500; radDelete.Top = 24; radDelete.Width = 150;
            radReplace = new RadioButton(); radReplace.Text = "替换源文件"; radReplace.Left = 660; radReplace.Top = 24; radReplace.Width = 110;

            Label lblOut = new Label(); lblOut.Text = "输出目录："; lblOut.Left = 12; lblOut.Top = 72; lblOut.Width = 70;
            txtOutDir = new TextBox(); txtOutDir.Left = 88; txtOutDir.Top = 68; txtOutDir.Width = 620;
            txtOutDir.Text = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "输出");
            btnBrowseOut = new Button(); btnBrowseOut.Text = "浏览…"; btnBrowseOut.Left = 720; btnBrowseOut.Top = 66; btnBrowseOut.Width = 80;
            btnBrowseOut.Click += delegate { BtnBrowseOut_Click(); };

            radKeep.CheckedChanged += delegate { UpdateOutDirState(); };
            radDelete.CheckedChanged += delegate { UpdateOutDirState(); };
            radReplace.CheckedChanged += delegate { UpdateOutDirState(); };

            opt.Controls.Add(lblPreset); opt.Controls.Add(cboPreset);
            opt.Controls.Add(radKeep); opt.Controls.Add(radDelete); opt.Controls.Add(radReplace);
            opt.Controls.Add(lblOut); opt.Controls.Add(txtOutDir); opt.Controls.Add(btnBrowseOut);
            Controls.Add(opt);

            // 底部控制区
            Panel bottom = new Panel();
            bottom.Dock = DockStyle.Bottom; bottom.Height = 150; bottom.Padding = new Padding(8, 6, 8, 6);

            Panel buttons = new Panel(); buttons.Dock = DockStyle.Top; buttons.Height = 36;
            btnStart = MakeButton("开始", BtnStart_Click);
            btnPause = MakeButton("暂停", BtnPause_Click);
            btnResume = MakeButton("继续", BtnResume_Click);
            btnStop = MakeButton("停止", BtnStop_Click);
            btnPause.Enabled = false; btnResume.Enabled = false; btnStop.Enabled = false;
            buttons.Controls.Add(btnStart); buttons.Controls.Add(btnPause);
            buttons.Controls.Add(btnResume); buttons.Controls.Add(btnStop);
            ArrangeBottomButtons(buttons);

            overall = new ProgressBar(); overall.Left = 8; overall.Top = 48; overall.Width = 700; overall.Height = 18;
            lblCount = new Label(); lblCount.Left = 720; lblCount.Top = 48; lblCount.Width = 220; lblCount.Text = "队列 0/0";

            logBox = new TextBox(); logBox.Multiline = true; logBox.ReadOnly = true;
            logBox.ScrollBars = ScrollBars.Vertical; logBox.Left = 8; logBox.Top = 76; logBox.Width = 930; logBox.Height = 64;

            bottom.Controls.Add(buttons); bottom.Controls.Add(overall);
            bottom.Controls.Add(lblCount); bottom.Controls.Add(logBox);
            Controls.Add(bottom);

            list.BringToFront();
        }

        private Button MakeButton(string text, EventHandler handler)
        {
            Button b = new Button();
            b.Text = text; b.Width = 92; b.Height = 26; b.Top = 5;
            b.Click += handler;
            return b;
        }

        private void ArrangeTopButtons(Panel panel)
        {
            int x = 8;
            foreach (Control c in panel.Controls) { c.Left = x; x += c.Width + 8; }
        }

        private void ArrangeBottomButtons(Panel p)
        {
            int x = 8;
            foreach (Control c in p.Controls) { c.Left = x; x += c.Width + 8; }
        }

        private void UpdateOutDirState()
        {
            bool replace = radReplace.Checked;
            txtOutDir.Enabled = !replace;
            btnBrowseOut.Enabled = !replace;
        }

        private void BtnBrowseOut_Click()
        {
            FolderBrowserDialog dlg = new FolderBrowserDialog();
            if (Directory.Exists(txtOutDir.Text)) dlg.SelectedPath = txtOutDir.Text;
            if (dlg.ShowDialog(this) == DialogResult.OK) txtOutDir.Text = dlg.SelectedPath;
        }

        private void BtnAddFile_Click(object sender, EventArgs e)
        {
            OpenFileDialog dlg = new OpenFileDialog();
            dlg.Multiselect = true;
            dlg.Filter = "视频文件|*.mp4;*.mov;*.m4v;*.mkv;*.webm;*.ts;*.m2ts;*.flv;*.ogv;*.avi;*.mxf;*.3gp;*.rmvb;*.rm;*.mpg;*.mpeg;*.vob;*.wmv;*.asf|所有文件|*.*";
            if (dlg.ShowDialog(this) == DialogResult.OK) AddFiles(dlg.FileNames);
        }

        private void BtnAddDir_Click(object sender, EventArgs e)
        {
            FolderBrowserDialog dlg = new FolderBrowserDialog();
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            SearchOption opt = chkRecursive.Checked ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
            try
            {
                string[] files = Directory.GetFiles(dlg.SelectedPath, "*.*", opt)
                    .Where(f => VideoExt.Contains(Path.GetExtension(f).ToLower())).ToArray();
                AddFiles(files, dlg.SelectedPath);
            }
            catch (Exception ex) { Log("读取目录失败：" + ex.Message); }
        }

        private void AddFiles(string[] files)
        {
            AddFiles(files, null);
        }

        private void AddFiles(string[] files, string rootDir)
        {
            foreach (string f in files)
            {
                if (items.Any(q => string.Equals(q.Source, f, StringComparison.OrdinalIgnoreCase))) continue;
                QueueItem item = new QueueItem();
                item.Source = f;
                item.RelPath = MakeRelPath(f, rootDir);
                items.Add(item);
                ListViewItem row = new ListViewItem("等待");
                row.SubItems.Add(Path.GetFileName(f));
                row.SubItems.Add(f);
                row.SubItems.Add("");
                row.SubItems.Add("0%");
                row.SubItems.Add("");
                list.Items.Add(row);
                rowMap[item] = row;
            }
            RefreshCount();
        }

        // 相对路径：目录导入时保留子目录结构；单选文件时仅用文件名
        private static string MakeRelPath(string file, string rootDir)
        {
            if (!string.IsNullOrEmpty(rootDir))
            {
                string fullRoot = Path.GetFullPath(rootDir).TrimEnd('\\', '/');
                string fullFile = Path.GetFullPath(file);
                if (fullFile.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
                {
                    string rel = fullFile.Substring(fullRoot.Length).TrimStart('\\', '/');
                    if (rel.Length > 0) return rel;
                }
            }
            return Path.GetFileName(file);
        }

        private void BtnRemove_Click(object sender, EventArgs e)
        {
            List<QueueItem> remove = new List<QueueItem>();
            foreach (ListViewItem r in list.SelectedItems)
            {
                QueueItem it = rowMap.FirstOrDefault(kv => kv.Value == r).Key;
                if (it != null) remove.Add(it);
            }
            foreach (QueueItem it in remove)
            {
                list.Items.Remove(rowMap[it]);
                rowMap.Remove(it);
                items.Remove(it);
            }
            RefreshCount();
        }

        private void BtnClear_Click(object sender, EventArgs e)
        {
            items.Clear(); rowMap.Clear(); list.Items.Clear(); RefreshCount();
        }

        private SourceMode CurrentMode()
        {
            if (radReplace.Checked) return SourceMode.Replace;
            if (radDelete.Checked) return SourceMode.Delete;
            return SourceMode.Keep;
        }

        private void BtnStart_Click(object sender, EventArgs e)
        {
            if (items.Count == 0) { MessageBox.Show("请先添加要转换的视频。"); return; }
            if (worker != null && worker.IsAlive) return;
            stopFlag = false; suspended = false;
            btnStart.Enabled = false; btnPause.Enabled = true; btnResume.Enabled = false; btnStop.Enabled = true;
            worker = new Thread(RunQueue);
            worker.IsBackground = true;
            worker.Start();
        }

        private void BtnPause_Click(object sender, EventArgs e)
        {
            if (currentProcess != null && !currentProcess.HasExited)
            {
                NativeMethods.NtSuspendProcess(currentProcess.Handle);
                suspended = true;
            }
            btnPause.Enabled = false; btnResume.Enabled = true;
            Log("已暂停（当前任务挂起）");
        }

        private void BtnResume_Click(object sender, EventArgs e)
        {
            if (currentProcess != null && suspended)
            {
                NativeMethods.NtResumeProcess(currentProcess.Handle);
                suspended = false;
            }
            btnPause.Enabled = true; btnResume.Enabled = false;
            Log("继续转换");
        }

        private void BtnStop_Click(object sender, EventArgs e)
        {
            stopFlag = true;
            Log("收到停止指令，正在中止当前任务…");
        }

        private void RunQueue()
        {
            Preset preset = PresetList.Find(cboPreset.Text);
            SourceMode mode = CurrentMode();
            string outDir = txtOutDir.Text.Trim();
            int total = items.Count;
            int done = 0, failed = 0;

            foreach (QueueItem item in items.ToArray())
            {
                if (stopFlag) { SetState(item, ItemState.Aborted, "已中止"); continue; }
                if (item.State == ItemState.Done || item.State == ItemState.Skipped) continue;

                SetState(item, ItemState.Running, "探测中…");
                try
                {
                    item.Info = engine.Probe(item.Source);
                    if (string.IsNullOrEmpty(item.Info.Video))
                    {
                        SetState(item, ItemState.Failed, "无法读取视频流");
                        failed++; continue;
                    }

                    bool vMatch, aMatch; string action;
                    bool needConvert = engine.Plan(preset, item, out vMatch, out aMatch, out action);
                    item.Detail = action;
                    UpdateRow(item);

                    if (!needConvert)
                    {
                        SetState(item, ItemState.Skipped, action);
                        done++; continue;
                    }

                    // 解析输出路径：保留相对子目录结构
                    string relDir = Path.GetDirectoryName(item.RelPath);
                    string workDir;
                    if (mode == SourceMode.Replace)
                    {
                        workDir = Path.GetDirectoryName(item.Source);
                    }
                    else if (string.IsNullOrEmpty(relDir))
                    {
                        workDir = outDir;
                    }
                    else
                    {
                        workDir = Path.Combine(outDir, relDir);
                    }
                    Directory.CreateDirectory(workDir);
                    string baseName = Path.GetFileNameWithoutExtension(item.RelPath);
                    string finalPath = UniquePath(workDir, baseName, preset.Ext);
                    bool sameExt = Path.GetExtension(item.Source).Equals("." + preset.Ext, StringComparison.OrdinalIgnoreCase);
                    if (mode == SourceMode.Replace && sameExt)
                    {
                        // 同容器：先写临时文件，成功后覆盖回源路径
                        item.WorkPath = item.Source + ".conv~";
                        item.Output = item.Source;
                    }
                    else
                    {
                        item.WorkPath = finalPath;
                        item.Output = finalPath;
                    }
                    UpdateRow(item);

                    Log("开始：" + Path.GetFileName(item.Source) + " → " + action);
                    Process proc;
                    bool ok = engine.Run(item, preset, vMatch, aMatch,
                        delegate(double pc) { UpdateProgress(item, pc); },
                        delegate { return stopFlag; }, out proc);
                    AttachProcess(null);

                    if (stopFlag)
                    {
                        SafeDelete(item.WorkPath);
                        SetState(item, ItemState.Aborted, "已中止");
                        continue;
                    }

                    if (!ok || !File.Exists(item.WorkPath) || new FileInfo(item.WorkPath).Length == 0)
                    {
                        SafeDelete(item.WorkPath);
                        SetState(item, ItemState.Failed, "转换失败");
                        failed++;
                        Log("失败：" + item.Source);
                        continue;
                    }

                    // 轻量检查：只读文件头确认输出含视频流（不解码整文件，避免翻倍耗时）
                    MediaInfo outInfo = engine.Probe(item.WorkPath);
                    if (string.IsNullOrEmpty(outInfo.Video))
                    {
                        SafeDelete(item.WorkPath);
                        SetState(item, ItemState.Failed, "输出无视频流");
                        failed++;
                        Log("失败：" + item.Source);
                        continue;
                    }

                    // 成功后按模式处理源文件
                    if (mode == SourceMode.Replace)
                    {
                        if (item.WorkPath != item.Output)
                        {
                            SafeDelete(item.Source);
                            File.Move(item.WorkPath, item.Output);
                        }
                        else
                        {
                            SafeDelete(item.Source);
                        }
                        item.Output = item.Source;
                    }
                    else if (mode == SourceMode.Delete)
                    {
                        SafeDelete(item.Source);
                    }

                    UpdateProgress(item, 100);
                    SetState(item, ItemState.Done, action);
                    done++;
                    Log("完成：" + Path.GetFileName(item.Source));
                }
                catch (Exception ex)
                {
                    SetState(item, ItemState.Failed, ex.Message);
                    failed++;
                    Log("异常：" + ex.Message);
                }
                RefreshCountSafe(done, failed, total);
            }

            InvokeSafe(delegate
            {
                btnStart.Enabled = true; btnPause.Enabled = false;
                btnResume.Enabled = false; btnStop.Enabled = false;
                lblCount.Text = "队列 " + done + "/" + total + "，失败 " + failed;
            });
            Log("队列结束：完成 " + done + "，失败 " + failed);
        }

        private string UniquePath(string dir, string baseName, string ext)
        {
            string p = Path.Combine(dir, baseName + "." + ext);
            if (!File.Exists(p)) return p;
            for (int i = 2; ; i++)
            {
                p = Path.Combine(dir, baseName + " (" + i + ")." + ext);
                if (!File.Exists(p)) return p;
            }
        }

        private void SafeDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }

        private void SetState(QueueItem item, ItemState state, string status)
        {
            item.State = state;
            InvokeSafe(delegate
            {
                ListViewItem row;
                if (rowMap.TryGetValue(item, out row))
                {
                    row.SubItems[0].Text = StatusText(state);
                    row.SubItems[3].Text = item.Output;
                    row.SubItems[5].Text = item.Detail;
                }
            });
        }

        private void UpdateRow(QueueItem item)
        {
            InvokeSafe(delegate
            {
                ListViewItem row;
                if (rowMap.TryGetValue(item, out row))
                {
                    row.SubItems[3].Text = item.Output;
                    row.SubItems[5].Text = item.Detail;
                }
            });
        }

        private void UpdateProgress(QueueItem item, double pc)
        {
            item.Progress = pc;
            InvokeSafe(delegate
            {
                ListViewItem row;
                if (rowMap.TryGetValue(item, out row)) row.SubItems[4].Text = ((int)Math.Round(pc)) + "%";
                overall.Value = (int)Math.Min(100, pc);
            });
        }

        private static string StatusText(ItemState s)
        {
            switch (s)
            {
                case ItemState.Running: return "运行中";
                case ItemState.Paused: return "已暂停";
                case ItemState.Done: return "完成";
                case ItemState.Failed: return "失败";
                case ItemState.Skipped: return "跳过";
                case ItemState.Aborted: return "已中止";
                default: return "等待";
            }
        }

        private void RefreshCount()
        {
            lblCount.Text = "队列 " + items.Count + "/" + items.Count;
        }

        private void RefreshCountSafe(int done, int failed, int total)
        {
            InvokeSafe(delegate { lblCount.Text = "队列 " + done + "/" + total + "，失败 " + failed; });
        }

        private void Log(string text)
        {
            InvokeSafe(delegate
            {
                logBox.AppendText(DateTime.Now.ToString("HH:mm:ss") + "  " + text + Environment.NewLine);
            });
        }

        private void InvokeSafe(Action a)
        {
            if (IsDisposed) return;
            try
            {
                if (InvokeRequired) Invoke(a); else a();
            }
            catch { }
        }

        // 供引擎线程记录当前进程，用于暂停/继续
        public void AttachProcess(Process p) { currentProcess = p; }
    }

    public static class SelfTest
    {
        public static void Run(string[] args)
        {
            // --selftest <source> <presetNameOrIndex> <workOutput>
            if (args.Length < 4) { Console.WriteLine("usage: --selftest <source> <preset> <output>"); return; }
            string src = args[1];
            Preset preset = PresetList.Find(args[2]);
            string outp = args[3];

            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string ff = Path.Combine(baseDir, "ffmpeg.exe");
            if (!File.Exists(ff)) ff = "ffmpeg.exe";
            Engine engine = new Engine(ff);

            MediaInfo info = engine.Probe(src);
            Console.WriteLine("source video=" + info.Video + " audio=" + info.Audio + " duration=" + info.DurationSec.ToString("0.0"));

            QueueItem item = new QueueItem();
            item.Source = src; item.Info = info; item.WorkPath = outp;
            bool vMatch, aMatch; string action;
            bool need = engine.Plan(preset, item, out vMatch, out aMatch, out action);
            Console.WriteLine("videoMatch=" + vMatch + " audioMatch=" + aMatch + " action=" + action + " needConvert=" + need);

            if (!need) { Console.WriteLine("skip, no encode needed"); return; }
            bool stop = false;
            Process proc;
            bool ok = engine.Run(item, preset, vMatch, aMatch, delegate(double pc) { }, delegate { return stop; }, out proc);
            Console.WriteLine("encodeOK=" + ok + " output=" + outp + " size=" + (File.Exists(outp) ? new FileInfo(outp).Length.ToString() : "0"));
            MediaInfo outInfo = engine.Probe(outp);
            Console.WriteLine("outVideo=" + outInfo.Video + " outAudio=" + outInfo.Audio);
            Environment.Exit(ok && !string.IsNullOrEmpty(outInfo.Video) ? 0 : 1);
        }

        private static readonly string[] BatchExt = new string[]
        {".mp4", ".mov", ".m4v", ".mkv", ".webm", ".ts", ".m2ts", ".flv", ".ogv",
          ".avi", ".mxf", ".3gp", ".rmvb", ".rm", ".mpg", ".mpeg", ".vob", ".wmv", ".asf" };

        private static string BatchUniquePath(string dir, string baseName, string ext)
        {
            string p = Path.Combine(dir, baseName + "." + ext);
            if (!File.Exists(p)) return p;
            for (int i = 2; ; i++)
            {
                p = Path.Combine(dir, baseName + " (" + i + ")." + ext);
                if (!File.Exists(p)) return p;
            }
        }

        // --batchtest <sourceDir> <outDir> <preset>：按相对子目录结构批量转换（无头验证）
        public static void Batch(string[] args)
        {
            if (args.Length < 4) { Console.WriteLine("usage: --batchtest <sourceDir> <outDir> <preset>"); return; }
            string srcDir = Path.GetFullPath(args[1]);
            string outDir = Path.GetFullPath(args[2]);
            Preset preset = PresetList.Find(args[3]);

            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string ff = Path.Combine(baseDir, "ffmpeg.exe");
            if (!File.Exists(ff)) ff = "ffmpeg.exe";
            Engine engine = new Engine(ff);

            string[] files = Directory.GetFiles(srcDir, "*.*", SearchOption.AllDirectories)
                .Where(f => BatchExt.Contains(Path.GetExtension(f).ToLower())).ToArray();

            int ok = 0, fail = 0, skip = 0;
            foreach (string f in files)
            {
                string rel = Path.GetFullPath(f).Substring(srcDir.Length).TrimStart('\\', '/');
                MediaInfo info = engine.Probe(f);
                QueueItem item = new QueueItem();
                item.Source = f; item.RelPath = rel; item.Info = info;

                bool vMatch, aMatch; string action;
                bool need = engine.Plan(preset, item, out vMatch, out aMatch, out action);
                if (!need) { skip++; Console.WriteLine("SKIP " + rel); continue; }

                string relDir = Path.GetDirectoryName(rel);
                string workDir = string.IsNullOrEmpty(relDir) ? outDir : Path.Combine(outDir, relDir);
                Directory.CreateDirectory(workDir);
                string baseName = Path.GetFileNameWithoutExtension(rel);
                string outp = BatchUniquePath(workDir, baseName, preset.Ext);
                item.WorkPath = outp;

                bool stop = false;
                Process proc;
                bool done = engine.Run(item, preset, vMatch, aMatch, delegate(double pc) { }, delegate { return stop; }, out proc);
                MediaInfo outInfo = File.Exists(outp) ? engine.Probe(outp) : new MediaInfo();

                if (done && File.Exists(outp) && new FileInfo(outp).Length > 0 && !string.IsNullOrEmpty(outInfo.Video))
                {
                    ok++;
                    Console.WriteLine("OK   " + rel + "  ->  " + Path.GetFullPath(outp) + "  [" + action + "]");
                }
                else
                {
                    fail++;
                    Console.WriteLine("FAIL " + rel);
                }
            }
            Console.WriteLine("batch done: ok=" + ok + " fail=" + fail + " skip=" + skip);
            Environment.Exit(fail == 0 ? 0 : 1);
        }
    }

    public static class Program
    {
        [STAThread]
        public static void Main(string[] args)
        {
            if (args.Length >= 1 && args[0] == "--selftest")
            {
                SelfTest.Run(args);
                return;
            }
            if (args.Length >= 1 && args[0] == "--batchtest")
            {
                SelfTest.Batch(args);
                return;
            }
            if (args.Length >= 1 && args[0] == "--formtest")
            {
                try
                {
                    MainForm f = new MainForm();
                    System.Threading.Thread.Sleep(200);
                    f.Dispose();
                    Console.WriteLine("formOK");
                }
                catch (Exception ex)
                {
                    Console.WriteLine("formFAIL " + ex);
                    Environment.Exit(1);
                }
                return;
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
        }
    }
}
