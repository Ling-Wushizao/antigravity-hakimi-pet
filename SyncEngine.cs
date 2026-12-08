using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace HakimiPet
{
    public enum PetMood
    {
        Offline,
        Idle,
        Sleepy,
        Thinking,
        Coding,
        RunningCommand,
        Searching,
        Worried,
        Hissing,
        Happy
    }

    public class SyncSnapshot
    {
        public PetMood Mood { get; set; }
        public bool AntigravityRunning { get; set; }
        public bool LanguageServerRunning { get; set; }
        public double LanguageServerCpu { get; set; }
        public string RunState { get; set; }
        public string ActiveTool { get; set; }
        public string StatusMessage { get; set; }
        public string SyncSource { get; set; }
        public string TaskTitle { get; set; }
        public int CompletionSerial { get; set; }
        public int ErrorSerial { get; set; }
        public int ConsecutiveErrors { get; set; }
        public DateTime LastActivityUtc { get; set; }

        public SyncSnapshot()
        {
            Mood = PetMood.Idle;
            RunState = "UNKNOWN";
            ActiveTool = "";
            StatusMessage = "哈基米上线啦~";
            SyncSource = "Initializing";
            TaskTitle = "";
            LastActivityUtc = DateTime.UtcNow;
        }
    }

    /// <summary>
    /// 同步 Antigravity 状态：进程 + transcript 增量解析（FileSystemWatcher）+ 可选 ConversationService API。
    /// 一次对话回合从 USER_INPUT 开始，到不带工具调用的最终 PLANNER_RESPONSE 结束，期间都算“忙碌”。
    /// </summary>
    public class AntigravitySyncEngine : IDisposable
    {
        private class FileState
        {
            public long Offset = -1;
            public int LastStep = -1;
            public bool TurnActive;
            public DateTime LastWriteUtc = DateTime.MinValue;
            public DateTime LastEventUtc = DateTime.MinValue;
            public PetMood BusyMood = PetMood.Thinking;
            public string BusyTool = "";
            public string BusyMessage = "";
        }

        private static readonly Regex ExitCodeRegex = new Regex(@"Command exited with code (-?\d+)", RegexOptions.Compiled);
        private static readonly Regex ToolNameRegex = new Regex("\"name\"\\s*:\\s*\"([^\"]+)\"", RegexOptions.Compiled);
        private static readonly Regex UserRequestRegex = new Regex(@"<USER_REQUEST>\s*([\s\S]*?)\s*</USER_REQUEST>", RegexOptions.Compiled);
        private static readonly Regex WhitespaceRegex = new Regex(@"\s+", RegexOptions.Compiled);

        private const double TurnTimeoutSeconds = 600.0;
        private const double SleepAfterSeconds = 150.0;

        private readonly string _brainDir;
        private readonly string _lsAddress;
        private readonly string _csrfToken;
        private readonly bool _apiEnabled;
        private readonly JavaScriptSerializer _serializer;
        private readonly Timer _pollTimer;
        private readonly object _pollLock = new object();
        private readonly Dictionary<string, FileState> _files = new Dictionary<string, FileState>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _dirty = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private FileSystemWatcher _watcher;
        private volatile bool _forceRescan;
        private DateTime _lastRescanUtc = DateTime.MinValue;
        private bool _isPolling;
        private bool _disposed;

        // Process CPU sampling
        private int _lastLsPid = -1;
        private TimeSpan _lastLsCpuTime = TimeSpan.Zero;
        private DateTime _lastCpuSampleUtc = DateTime.MinValue;

        // API state
        private int _apiFailCount;
        private DateTime _lastApiQueryUtc = DateTime.MinValue;
        private bool _apiGotState;
        private bool _apiRunning;
        private bool _apiCancelling;
        private bool _wasApiRunning;

        // Event state
        private DateTime _lastActivityUtc = DateTime.UtcNow;
        private DateTime _happyUntilUtc = DateTime.MinValue;
        private DateTime _worriedUntilUtc = DateTime.MinValue;
        private DateTime _hissUntilUtc = DateTime.MinValue;
        private DateTime _hissCooldownUntilUtc = DateTime.MinValue;
        private int _consecutiveErrors;
        private int _completionSerial;
        private int _errorSerial;
        private string _taskTitle = "";

        public event Action<SyncSnapshot> SnapshotUpdated;

        public AntigravitySyncEngine(string lsAddress, string csrfToken, string conversationId)
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            _brainDir = Path.Combine(home, ".gemini", "antigravity", "brain");
            _lsAddress = lsAddress ?? "";
            _csrfToken = csrfToken ?? "";
            _apiEnabled = !string.IsNullOrEmpty(_lsAddress) && !string.IsNullOrEmpty(_csrfToken);
            _serializer = new JavaScriptSerializer();
            _serializer.MaxJsonLength = int.MaxValue;
            ServicePointManager.Expect100Continue = false;

            try
            {
                InitialScan();
            }
            catch
            {
            }
            StartWatcher();
            _pollTimer = new Timer(OnPollTick, null, 300, 500);
        }

        // ---------------------------------------------------------------- File discovery

        private void InitialScan()
        {
            if (!Directory.Exists(_brainDir)) return;
            DateTime cutoff = DateTime.UtcNow.AddMinutes(-15);
            foreach (string dir in Directory.GetDirectories(_brainDir))
            {
                string path = Path.Combine(dir, ".system_generated", "logs", "transcript.jsonl");
                try
                {
                    if (File.Exists(path) && File.GetLastWriteTimeUtc(path) > cutoff)
                    {
                        PumpFile(path, false);
                    }
                }
                catch
                {
                }
            }
            _lastRescanUtc = DateTime.UtcNow;
        }

        private void StartWatcher()
        {
            try
            {
                if (!Directory.Exists(_brainDir)) return;
                _watcher = new FileSystemWatcher(_brainDir, "transcript.jsonl");
                _watcher.IncludeSubdirectories = true;
                _watcher.NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName;
                _watcher.InternalBufferSize = 32768;
                _watcher.Changed += OnFsEvent;
                _watcher.Created += OnFsEvent;
                _watcher.Error += delegate { _forceRescan = true; };
                _watcher.EnableRaisingEvents = true;
            }
            catch
            {
                _watcher = null;
            }
        }

        private void OnFsEvent(object sender, FileSystemEventArgs e)
        {
            lock (_dirty)
            {
                _dirty.Add(e.FullPath);
            }
        }

        private void Rescan(List<string> dirtyList)
        {
            if (!Directory.Exists(_brainDir)) return;
            DateTime cutoff = DateTime.UtcNow.AddMinutes(-15);
            foreach (string dir in Directory.GetDirectories(_brainDir))
            {
                string path = Path.Combine(dir, ".system_generated", "logs", "transcript.jsonl");
                try
                {
                    if (!File.Exists(path)) continue;
                    DateTime wt = File.GetLastWriteTimeUtc(path);
                    if (wt <= cutoff) continue;
                    FileState fs;
                    if (!_files.TryGetValue(path, out fs) || fs.LastWriteUtc < wt)
                    {
                        if (!dirtyList.Contains(path)) dirtyList.Add(path);
                    }
                }
                catch
                {
                }
            }
        }

        // ---------------------------------------------------------------- Polling

        private void OnPollTick(object state)
        {
            lock (_pollLock)
            {
                if (_isPolling || _disposed) return;
                _isPolling = true;
            }

            try
            {
                DateTime now = DateTime.UtcNow;
                List<string> dirtyList;
                lock (_dirty)
                {
                    dirtyList = new List<string>(_dirty);
                    _dirty.Clear();
                }

                double rescanInterval = _watcher == null ? 3.0 : 20.0;
                if (_forceRescan || (now - _lastRescanUtc).TotalSeconds > rescanInterval)
                {
                    _forceRescan = false;
                    _lastRescanUtc = now;
                    try
                    {
                        Rescan(dirtyList);
                    }
                    catch
                    {
                    }
                }

                for (int i = 0; i < dirtyList.Count; i++)
                {
                    try
                    {
                        PumpFile(dirtyList[i], true);
                    }
                    catch
                    {
                    }
                }

                SyncSnapshot snap = BuildSnapshot();
                Action<SyncSnapshot> handler = SnapshotUpdated;
                if (handler != null) handler(snap);
            }
            catch
            {
            }
            finally
            {
                lock (_pollLock)
                {
                    _isPolling = false;
                }
            }
        }

        // ---------------------------------------------------------------- Transcript parsing

        private void PumpFile(string path, bool live)
        {
            FileState fs;
            if (!_files.TryGetValue(path, out fs))
            {
                fs = new FileState();
                _files[path] = fs;
            }

            FileInfo fi = new FileInfo(path);
            if (!fi.Exists)
            {
                _files.Remove(path);
                return;
            }

            long len = fi.Length;
            fs.LastWriteUtc = fi.LastWriteTimeUtc;

            if (fs.Offset < 0 || len < fs.Offset) fs.Offset = Math.Max(0, len - 131072);
            if (len - fs.Offset > 1048576) fs.Offset = len - 262144;
            if (len <= fs.Offset) return;

            byte[] buf;
            using (FileStream f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                f.Seek(fs.Offset, SeekOrigin.Begin);
                int toRead = (int)(len - fs.Offset);
                buf = new byte[toRead];
                int read = 0;
                while (read < toRead)
                {
                    int n = f.Read(buf, read, toRead - read);
                    if (n <= 0) break;
                    read += n;
                }
                if (read < toRead) Array.Resize(ref buf, read);
            }

            int lastNl = Array.LastIndexOf(buf, (byte)'\n');
            if (lastNl < 0) return; // 行还没写完整

            string text = Encoding.UTF8.GetString(buf, 0, lastNl + 1);
            fs.Offset += lastNl + 1;

            string[] lines = text.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (!line.StartsWith("{\"step_index\"", StringComparison.Ordinal)) continue;
                ProcessLine(fs, line, live);
            }
        }

        private void ProcessLine(FileState fs, string line, bool liveAllowed)
        {
            int step = ExtractInt(line, "\"step_index\":");
            if (step >= 0)
            {
                if (step <= fs.LastStep) return;
                fs.LastStep = step;
            }

            int ci = line.IndexOf("\"content\":\"", StringComparison.Ordinal);
            string meta = ci >= 0 ? line.Substring(0, ci) : (line.Length > 600 ? line.Substring(0, 600) : line);
            string type = ExtractJsonString(meta, "\"type\":\"");
            string source = ExtractJsonString(meta, "\"source\":\"");
            string status = ExtractJsonString(meta, "\"status\":\"");

            DateTime now = DateTime.UtcNow;
            DateTime created;
            bool hasTime = TryParseCreated(meta, out created);
            bool live = liveAllowed && (!hasTime || (now - created).TotalSeconds < 90.0);
            DateTime evTime = hasTime ? created : now;
            if (evTime > fs.LastEventUtc) fs.LastEventUtc = evTime;

            if (type == "USER_INPUT")
            {
                fs.TurnActive = true;
                fs.BusyMood = PetMood.Thinking;
                fs.BusyTool = "";
                fs.BusyMessage = "收到新任务！大脑开机中…";
                if (source == "USER_EXPLICIT")
                {
                    string title = ExtractUserRequest(line);
                    if (!string.IsNullOrEmpty(title)) _taskTitle = title;
                    if (live)
                    {
                        _happyUntilUtc = DateTime.MinValue;
                        _worriedUntilUtc = DateTime.MinValue;
                        _consecutiveErrors = 0;
                    }
                }
            }
            else if (type == "PLANNER_RESPONSE")
            {
                int tc = line.IndexOf("\"tool_calls\":[", StringComparison.Ordinal);
                if (status == "ERROR")
                {
                    fs.TurnActive = false;
                    if (live) RegisterError(now);
                }
                else if (tc >= 0)
                {
                    string tool = PickTool(line.Substring(tc));
                    fs.TurnActive = true;
                    fs.BusyTool = tool;
                    fs.BusyMood = MapToolToMood(tool);
                    fs.BusyMessage = MapToolToMessage(tool);
                }
                else if (ci >= 0)
                {
                    // 不带工具调用的回复 = 本回合最终答复
                    fs.TurnActive = false;
                    if (live)
                    {
                        _completionSerial++;
                        _happyUntilUtc = now.AddSeconds(8.0);
                    }
                }
                else
                {
                    fs.TurnActive = true;
                    fs.BusyMood = PetMood.Thinking;
                    fs.BusyTool = "";
                    fs.BusyMessage = "大脑飞速运转思考中…";
                }
            }
            else if (type == "GENERIC")
            {
                // 工具结果返回，模型继续思考下一步
                fs.TurnActive = true;
                fs.BusyMood = PetMood.Thinking;
                fs.BusyTool = "";
                fs.BusyMessage = "消化结果中，思考下一步喵…";

                bool err = status == "ERROR";
                int code = int.MinValue;
                if (ci >= 0)
                {
                    // 只看输出开头，避免把文件内容里的字符串误判成报错
                    int start = ci + 11;
                    int take = Math.Min(500, line.Length - start);
                    if (take > 0)
                    {
                        Match m = ExitCodeRegex.Match(line.Substring(start, take));
                        if (m.Success)
                        {
                            int parsed;
                            if (int.TryParse(m.Groups[1].Value, out parsed)) code = parsed;
                        }
                    }
                }
                if (code != int.MinValue && code != 0) err = true;

                if (live)
                {
                    if (err) RegisterError(now);
                    else if (code == 0) _consecutiveErrors = 0;
                }
            }

            if (live) _lastActivityUtc = now;
        }

        private void RegisterError(DateTime now)
        {
            _consecutiveErrors++;
            _errorSerial++;
            if (_consecutiveErrors >= 2 && now > _hissCooldownUntilUtc)
            {
                _hissUntilUtc = now.AddSeconds(6.0);
                _hissCooldownUntilUtc = now.AddSeconds(30.0);
                _worriedUntilUtc = DateTime.MinValue;
            }
            else
            {
                _worriedUntilUtc = now.AddSeconds(6.0);
            }
        }

        private string ExtractUserRequest(string line)
        {
            try
            {
                Dictionary<string, object> obj = _serializer.DeserializeObject(line) as Dictionary<string, object>;
                if (obj == null) return "";
                object c;
                if (!obj.TryGetValue("content", out c) || c == null) return "";
                string content = c.ToString();
                Match m = UserRequestRegex.Match(content);
                string text = m.Success ? m.Groups[1].Value : content;
                text = WhitespaceRegex.Replace(text, " ").Trim();
                if (text.Length > 18) text = text.Substring(0, 18) + "…";
                return text;
            }
            catch
            {
                return "";
            }
        }

        private static string PickTool(string toolCallsJson)
        {
            string picked = "";
            MatchCollection matches = ToolNameRegex.Matches(toolCallsJson);
            for (int i = 0; i < matches.Count; i++)
            {
                string tn = matches[i].Groups[1].Value;
                if (tn == "update_focus" || tn == "update_steps")
                {
                    if (picked.Length == 0) picked = tn;
                    continue;
                }
                return tn;
            }
            return picked;
        }

        // ---------------------------------------------------------------- Snapshot

        private SyncSnapshot BuildSnapshot()
        {
            DateTime now = DateTime.UtcNow;
            SyncSnapshot snap = new SyncSnapshot();

            Process[] agyProcs = Process.GetProcessesByName("Antigravity");
            Process[] lsProcs = Process.GetProcessesByName("language_server");
            snap.AntigravityRunning = agyProcs.Length > 0;
            snap.LanguageServerRunning = lsProcs.Length > 0;
            snap.LanguageServerCpu = Math.Round(SampleCpu(lsProcs, now), 1);
            for (int i = 0; i < agyProcs.Length; i++) agyProcs[i].Dispose();
            for (int i = 0; i < lsProcs.Length; i++) lsProcs[i].Dispose();

            snap.TaskTitle = _taskTitle;
            snap.CompletionSerial = _completionSerial;
            snap.ErrorSerial = _errorSerial;
            snap.ConsecutiveErrors = _consecutiveErrors;
            snap.LastActivityUtc = _lastActivityUtc;

            if (!snap.AntigravityRunning && !snap.LanguageServerRunning)
            {
                snap.Mood = PetMood.Offline;
                snap.RunState = "OFFLINE";
                snap.SyncSource = "Process";
                snap.StatusMessage = "Antigravity 下线啦，本喵先睡了…";
                return snap;
            }

            // Optional API
            if (_apiEnabled && _apiFailCount < 5 && (now - _lastApiQueryUtc).TotalSeconds >= 1.5)
            {
                _lastApiQueryUtc = now;
                try
                {
                    QueryConversationApi();
                    _apiFailCount = 0;
                }
                catch
                {
                    _apiFailCount++;
                    _apiGotState = false;
                }
            }

            if (_apiGotState)
            {
                if (_wasApiRunning && !_apiRunning)
                {
                    // 被取消或结束：清理没写完的回合
                    foreach (FileState fs in _files.Values)
                    {
                        if (fs.TurnActive && (now - fs.LastWriteUtc).TotalSeconds > 5.0) fs.TurnActive = false;
                    }
                }
                if (_apiRunning) _lastActivityUtc = now;
                _wasApiRunning = _apiRunning;
            }

            bool anyTurn = false;
            FileState newest = null;
            List<string> prune = null;
            foreach (KeyValuePair<string, FileState> kv in _files)
            {
                FileState fs = kv.Value;
                if (fs.TurnActive && (now - fs.LastWriteUtc).TotalSeconds > TurnTimeoutSeconds) fs.TurnActive = false;
                if (fs.TurnActive)
                {
                    anyTurn = true;
                    if (newest == null || fs.LastEventUtc > newest.LastEventUtc) newest = fs;
                }
                else if ((now - fs.LastWriteUtc).TotalMinutes > 30)
                {
                    if (prune == null) prune = new List<string>();
                    prune.Add(kv.Key);
                }
            }
            if (prune != null)
            {
                for (int i = 0; i < prune.Count; i++) _files.Remove(prune[i]);
            }

            bool busy = anyTurn || (_apiGotState && _apiRunning);

            if (_apiGotState && _files.Count > 0) snap.SyncSource = "API + Transcript";
            else if (_apiGotState) snap.SyncSource = "API";
            else if (_files.Count > 0 || _watcher != null) snap.SyncSource = "Transcript";
            else snap.SyncSource = "Process";

            snap.RunState = busy ? "BUSY" : "IDLE";

            if (now < _hissUntilUtc)
            {
                snap.Mood = PetMood.Hissing;
                snap.StatusMessage = "连续翻车！哈——！！气死本喵了！";
            }
            else if (_apiGotState && _apiCancelling)
            {
                snap.Mood = PetMood.Worried;
                snap.StatusMessage = "任务被叫停啦…本喵先收手喵";
            }
            else if (busy)
            {
                if (now < _worriedUntilUtc)
                {
                    snap.Mood = PetMood.Worried;
                    snap.StatusMessage = "诶？好像报错了，本喵再想想…";
                }
                else if (newest != null)
                {
                    snap.Mood = newest.BusyMood;
                    snap.ActiveTool = newest.BusyTool;
                    snap.StatusMessage = string.IsNullOrEmpty(newest.BusyMessage) ? "正在努力干活喵~" : newest.BusyMessage;
                }
                else
                {
                    snap.Mood = PetMood.Thinking;
                    snap.StatusMessage = "大脑飞速运转思考中…";
                }
            }
            else if (now < _happyUntilUtc)
            {
                snap.Mood = PetMood.Happy;
                snap.StatusMessage = "搞定啦！快摸摸本喵~";
            }
            else if (now < _worriedUntilUtc)
            {
                snap.Mood = PetMood.Worried;
                snap.StatusMessage = "诶？好像报错了…";
            }
            else if ((now - _lastActivityUtc).TotalSeconds > SleepAfterSeconds && snap.LanguageServerCpu < 3.0)
            {
                snap.Mood = PetMood.Sleepy;
                snap.StatusMessage = "好安静…本喵先眯一会儿 Zzz";
            }
            else
            {
                snap.Mood = PetMood.Idle;
                snap.StatusMessage = "在线待命中，随时召唤本喵~";
            }

            return snap;
        }

        private double SampleCpu(Process[] lsProcs, DateTime now)
        {
            if (lsProcs.Length == 0) return 0.0;
            double cpu = 0.0;
            try
            {
                Process p = lsProcs[0];
                TimeSpan cur = p.TotalProcessorTime;
                if (p.Id == _lastLsPid && _lastCpuSampleUtc != DateTime.MinValue)
                {
                    double elapsedMs = (now - _lastCpuSampleUtc).TotalMilliseconds;
                    if (elapsedMs > 100)
                    {
                        cpu = ((cur - _lastLsCpuTime).TotalMilliseconds / (elapsedMs * Environment.ProcessorCount)) * 100.0;
                        if (cpu < 0) cpu = 0;
                    }
                }
                _lastLsPid = p.Id;
                _lastLsCpuTime = cur;
                _lastCpuSampleUtc = now;
            }
            catch
            {
            }
            return cpu;
        }

        private void QueryConversationApi()
        {
            string url = string.Format("http://{0}/product.v1.ConversationService/ListConversations", _lsAddress);
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "POST";
            req.ContentType = "application/json";
            req.Headers.Add("Connect-Protocol-Version", "1");
            req.Headers.Add("x-antigravity-csrf-token", _csrfToken);
            req.Timeout = 1200;
            req.ReadWriteTimeout = 1200;

            byte[] payload = Encoding.UTF8.GetBytes("{\"pageSize\":5,\"includeArchived\":false}");
            req.ContentLength = payload.Length;
            using (Stream s = req.GetRequestStream())
            {
                s.Write(payload, 0, payload.Length);
            }

            string json;
            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            using (StreamReader reader = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
            {
                json = reader.ReadToEnd();
            }

            Dictionary<string, object> root = _serializer.DeserializeObject(json) as Dictionary<string, object>;
            _apiGotState = false;
            _apiRunning = false;
            _apiCancelling = false;
            if (root == null) return;
            object convsObj;
            if (!root.TryGetValue("conversations", out convsObj)) return;
            object[] convs = convsObj as object[];
            if (convs == null) return;

            _apiGotState = true;
            for (int i = 0; i < convs.Length; i++)
            {
                Dictionary<string, object> conv = convs[i] as Dictionary<string, object>;
                if (conv == null) continue;
                object stObj;
                if (!conv.TryGetValue("state", out stObj)) continue;
                Dictionary<string, object> st = stObj as Dictionary<string, object>;
                if (st == null) continue;
                object rsObj;
                string rs = st.TryGetValue("runState", out rsObj) && rsObj != null ? rsObj.ToString() : "";
                if (rs == "RUN_STATE_RUNNING") _apiRunning = true;
                else if (rs == "RUN_STATE_CANCELLING") _apiCancelling = true;
            }
        }

        // ---------------------------------------------------------------- Helpers

        private static bool TryParseCreated(string meta, out DateTime created)
        {
            created = DateTime.MinValue;
            string s = ExtractJsonString(meta, "\"created_at\":\"");
            if (string.IsNullOrEmpty(s)) return false;
            return DateTime.TryParse(s, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out created);
        }

        private static int ExtractInt(string text, string key)
        {
            int idx = text.IndexOf(key, StringComparison.Ordinal);
            if (idx < 0) return -1;
            idx += key.Length;
            int end = idx;
            while (end < text.Length && (char.IsDigit(text[end]) || text[end] == '-')) end++;
            int val;
            if (int.TryParse(text.Substring(idx, end - idx), out val)) return val;
            return -1;
        }

        private static string ExtractJsonString(string text, string key)
        {
            int idx = text.IndexOf(key, StringComparison.Ordinal);
            if (idx < 0) return "";
            idx += key.Length;
            int end = text.IndexOf('"', idx);
            if (end < 0) return "";
            return text.Substring(idx, end - idx);
        }

        private static PetMood MapToolToMood(string toolName)
        {
            if (string.IsNullOrEmpty(toolName)) return PetMood.Thinking;
            string t = toolName.ToLowerInvariant();
            if (t.Contains("write") || t.Contains("edit") || t.Contains("replace")) return PetMood.Coding;
            if (t.Contains("command") || t.Contains("terminal") || t.Contains("workflow") || t.Contains("task")) return PetMood.RunningCommand;
            if (t.Contains("search") || t.Contains("read") || t.Contains("list") || t.Contains("grep") || t.Contains("find") || t.Contains("browser") || t.Contains("doc"))
                return PetMood.Searching;
            return PetMood.Thinking;
        }

        private static string MapToolToMessage(string toolName)
        {
            if (string.IsNullOrEmpty(toolName)) return "正在思考中喵…";
            string t = toolName.ToLowerInvariant();
            if (t.Contains("write") || t.Contains("edit") || t.Contains("replace")) return "啪嗒啪嗒敲代码中喵~";
            if (t.Contains("command") || t.Contains("terminal")) return "正在跑终端命令喵！";
            if (t.Contains("search") || t.Contains("doc")) return "上网冲浪翻资料喵~";
            if (t.Contains("read") || t.Contains("list") || t.Contains("grep") || t.Contains("find")) return "火眼金睛读代码中…";
            if (t.Contains("browser")) return "正在帮你操作浏览器喵~";
            if (t.Contains("subagent")) return "召唤影分身猫猫帮忙中…";
            if (t == "update_focus" || t == "update_steps") return "整理一下任务清单喵~";
            return "正在处理：" + toolName;
        }

        public void Dispose()
        {
            _disposed = true;
            if (_pollTimer != null) _pollTimer.Dispose();
            if (_watcher != null)
            {
                _watcher.EnableRaisingEvents = false;
                _watcher.Dispose();
            }
        }
    }
}
