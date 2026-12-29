using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace CommandPalette
{
    internal sealed class Preferences
    {
        internal static readonly string DataDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CommandPalette");
        private static readonly string ConfigPath = Path.Combine(DataDirectory, "settings.json");

        public bool PinWindowsEnabled { get; set; }
        public bool MouseFinderEnabled { get; set; }
        public uint PinHotkeyModifiers { get; set; }
        public uint PinHotkeyKey { get; set; }
        public string Hotkey { get; set; }
        public uint HotkeyModifiers { get; set; }
        public uint HotkeyKey { get; set; }
        public string[] Folders { get; set; }
        public string SourceLanguage { get; set; }
        public string TargetLanguage { get; set; }

        public Preferences()
        {
            PinWindowsEnabled = true;
            MouseFinderEnabled = true;
            Hotkey = "Alt + Space";
            Folders = new[] {
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                KnownDownloads()
            }.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            SourceLanguage = "auto";
            TargetLanguage = "auto";
        }

        internal static Preferences Load()
        {
            try
            {
                if (File.Exists(ConfigPath))
                {
                    var config = new JavaScriptSerializer().Deserialize<Preferences>(File.ReadAllText(ConfigPath));
                    if (config != null)
                    {
                        config.Folders = (config.Folders ?? new string[0])
                            .Where(folder => !string.IsNullOrWhiteSpace(folder))
                            .Distinct(StringComparer.OrdinalIgnoreCase)
                            .ToArray();
                        return config;
                    }
                }
            }
            catch (Exception ex)
            {
                Trace.WriteLine(ex);
            }
            return new Preferences();
        }

        internal void Save()
        {
            Directory.CreateDirectory(DataDirectory);
            string temporaryPath = ConfigPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporaryPath, new JavaScriptSerializer().Serialize(this), new UTF8Encoding(false));
                if (File.Exists(ConfigPath))
                    File.Replace(temporaryPath, ConfigPath, null);
                else
                    File.Move(temporaryPath, ConfigPath);
            }
            catch
            {
                try { if (File.Exists(temporaryPath)) File.Delete(temporaryPath); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                throw;
            }
        }

        private static string KnownDownloads()
        {
            var id = new Guid("374DE290-123F-4565-9164-39C4925E467B");
            IntPtr path;
            if (SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out path) == 0 && path != IntPtr.Zero)
            {
                try { return Marshal.PtrToStringUni(path); }
                finally { Marshal.FreeCoTaskMem(path); }
            }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        }

        [DllImport("shell32.dll")]
        private static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);
    }

    internal sealed class SearchItem
    {
        internal readonly string Name;
        internal readonly string Target;
        internal readonly string Kind;
        internal readonly string Aliases;

        internal SearchItem(string name, string target, string kind, string aliases = "")
        {
            Name = name;
            Target = target;
            Kind = kind;
            Aliases = aliases;
        }

        internal int Rank(string query, string[] words)
        {
            if (Name.Equals(query, StringComparison.OrdinalIgnoreCase)) return 0;
            if (Name.StartsWith(query, StringComparison.OrdinalIgnoreCase)) return 1;
            if (Name.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0) return 2;
            if (Aliases.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0) return 2;
            foreach (string word in words)
            {
                if (Name.IndexOf(word, StringComparison.OrdinalIgnoreCase) < 0 &&
                    Aliases.IndexOf(word, StringComparison.OrdinalIgnoreCase) < 0 &&
                    Target.IndexOf(word, StringComparison.OrdinalIgnoreCase) < 0)
                    return -1;
            }
            return 3;
        }
    }

    internal sealed class Catalog : IDisposable
    {
        internal const int EntryLimit = 200000;
        internal List<SearchItem> Apps = new List<SearchItem>();
        internal List<SearchItem> Files = new List<SearchItem>();
        internal string Status = "正在建立本地索引…";
        internal bool Busy;
        internal event Action Updated;
        private CancellationTokenSource refresh;

        internal async void Refresh(string[] roots)
        {
            if (refresh != null) refresh.Cancel();
            var operation = new CancellationTokenSource();
            refresh = operation;
            Busy = true;
            Status = Files.Count == 0 ? "正在建立本地索引…" : "正在刷新本地索引…";
            Notify();
            try
            {
                var apps = await LoadAppsAsync();
                operation.Token.ThrowIfCancellationRequested();
                Apps = apps;
                Notify();
                var output = await Task.Run(() => Index(roots, operation.Token), operation.Token);
                operation.Token.ThrowIfCancellationRequested();
                Files = output.Items;
                Status = string.Format("已索引 {0:N0} 个文件和文件夹 · {1:N0} 个应用", Files.Count, Apps.Count);
                if (output.Limited) Status += " · 已达 20 万项上限";
                if (output.Skipped > 0) Status += string.Format(" · 跳过 {0:N0} 个无法访问的位置", output.Skipped);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Trace.WriteLine(ex);
                if (refresh == operation) Status = "本地索引刷新失败";
            }
            finally
            {
                if (refresh == operation)
                {
                    refresh = null;
                    Busy = false;
                    Notify();
                }
                operation.Dispose();
            }
        }

        internal void Notify()
        {
            if (Updated != null) Updated();
        }

        private static Task<List<SearchItem>> LoadAppsAsync()
        {
            var result = new TaskCompletionSource<List<SearchItem>>();
            var thread = new Thread(() =>
            {
                try { result.SetResult(LoadApps()); }
                catch (Exception ex) { result.SetException(ex); }
            });
            thread.IsBackground = true;
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            return result.Task;
        }

        private static List<SearchItem> LoadApps()
        {
            var apps = new Dictionary<string, SearchItem>(StringComparer.OrdinalIgnoreCase);
            var builtIns = new[] {
                new SearchItem("文件资源管理器", "explorer.exe", "应用", "explorer file manager"),
                new SearchItem("系统设置", "ms-settings:", "应用", "settings 设置"),
                new SearchItem("Windows PowerShell", "powershell.exe", "应用", "终端 shell"),
                new SearchItem("计算器", "calc.exe", "应用", "calculator calc"),
                new SearchItem("记事本", "notepad.exe", "应用", "notepad"),
                new SearchItem("任务管理器", "taskmgr.exe", "应用", "task manager taskmgr"),
                new SearchItem("画图", "mspaint.exe", "应用", "paint mspaint"),
                new SearchItem("命令提示符", "cmd.exe", "应用", "cmd command prompt")
            };
            foreach (var item in builtIns) apps[item.Name] = item;

            foreach (var location in new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.CommonPrograms })
            {
                string folder = Environment.GetFolderPath(location);
                if (!Directory.Exists(folder)) continue;
                var stack = new Stack<string>();
                stack.Push(folder);
                while (stack.Count > 0)
                {
                    try
                    {
                        foreach (var entry in new DirectoryInfo(stack.Pop()).EnumerateFileSystemInfos())
                        {
                            var attributes = entry.Attributes;
                            if ((attributes & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint)) != 0) continue;
                            if ((attributes & FileAttributes.Directory) != 0) stack.Push(entry.FullName);
                            else if (entry.Extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase) ||
                                     entry.Extension.Equals(".appref-ms", StringComparison.OrdinalIgnoreCase))
                            {
                                string name = Path.GetFileNameWithoutExtension(entry.Name);
                                if (!apps.ContainsKey(name)) apps.Add(name, new SearchItem(name, entry.FullName, "应用"));
                            }
                        }
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }

            object shell = null;
            object folderObject = null;
            object items = null;
            try
            {
                shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
                folderObject = Invoke(shell, "NameSpace", BindingFlags.InvokeMethod, "shell:AppsFolder");
                if (folderObject != null)
                {
                    items = Invoke(folderObject, "Items", BindingFlags.InvokeMethod);
                    int count = (int)Invoke(items, "Count", BindingFlags.GetProperty);
                    for (int index = 0; index < count; index++)
                    {
                        object item = null;
                        try
                        {
                            item = Invoke(items, "Item", BindingFlags.InvokeMethod, index);
                            if (item == null) continue;
                            string name = (string)Invoke(item, "Name", BindingFlags.GetProperty);
                            string path = (string)Invoke(item, "Path", BindingFlags.GetProperty);
                            if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(path) && !apps.ContainsKey(name))
                            {
                                string target = Path.IsPathRooted(path) ? path : "shell:AppsFolder\\" + path;
                                apps.Add(name, new SearchItem(name, target, "应用"));
                            }
                        }
                        catch (Exception ex) { Trace.WriteLine(ex.Message); }
                        finally { Release(item); }
                    }
                }
            }
            catch (Exception ex) { Trace.WriteLine(ex.Message); }
            finally
            {
                Release(items);
                Release(folderObject);
                Release(shell);
            }
            return apps.Values.OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        private static object Invoke(object value, string member, BindingFlags flags, params object[] args)
        {
            return value.GetType().InvokeMember(member, flags, null, value, args);
        }

        private static void Release(object value)
        {
            if (value != null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value);
        }

        private sealed class IndexResult
        {
            internal readonly List<SearchItem> Items = new List<SearchItem>();
            internal int Skipped;
            internal bool Limited;
        }

        private static IndexResult Index(string[] roots, CancellationToken token)
        {
            var output = new IndexResult();
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var stack = new Stack<DirectoryInfo>();

            foreach (string root in roots.Reverse())
            {
                try { stack.Push(new DirectoryInfo(root)); }
                catch (ArgumentException) { output.Skipped++; }
                catch (NotSupportedException) { output.Skipped++; }
                catch (IOException) { output.Skipped++; }
                catch (System.Security.SecurityException) { output.Skipped++; }
            }

            while (stack.Count > 0)
            {
                token.ThrowIfCancellationRequested();
                var folder = stack.Pop();
                if (!visited.Add(folder.FullName)) continue;
                if (output.Items.Count == EntryLimit)
                {
                    output.Limited = true;
                    break;
                }
                try
                {
                    output.Items.Add(new SearchItem(folder.Name, folder.FullName, "文件夹"));
                    foreach (var entry in folder.EnumerateFileSystemInfos())
                    {
                        token.ThrowIfCancellationRequested();
                        var attributes = entry.Attributes;
                        if ((attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                        if (output.Items.Count == EntryLimit)
                        {
                            output.Limited = true;
                            break;
                        }
                        if ((attributes & FileAttributes.Directory) != 0)
                        {
                            if ((attributes & FileAttributes.ReparsePoint) == 0) stack.Push((DirectoryInfo)entry);
                            else output.Items.Add(new SearchItem(entry.Name, entry.FullName, "文件夹"));
                        }
                        else output.Items.Add(new SearchItem(entry.Name, entry.FullName, "文件"));
                    }
                }
                catch (IOException) { output.Skipped++; }
                catch (UnauthorizedAccessException) { output.Skipped++; }
                catch (System.Security.SecurityException) { output.Skipped++; }
                if (output.Limited) break;
            }
            return output;
        }

        internal static List<SearchItem> Match(List<SearchItem> items, string query, int limit, CancellationToken token)
        {
            var matches = new List<SearchItem>[4];
            var words = query.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < matches.Length; i++) matches[i] = new List<SearchItem>();
            foreach (var item in items)
            {
                token.ThrowIfCancellationRequested();
                int rank = item.Rank(query, words);
                if (rank >= 0 && matches[rank].Count < limit) matches[rank].Add(item);
                if (matches[0].Count == limit) break;
            }
            return matches.SelectMany(group => group.OrderBy(item => item.Name.Length)
                .ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)).Take(limit).ToList();
        }

        public void Dispose()
        {
            if (refresh != null) refresh.Cancel();
        }
    }

    internal static class Calculator
    {
        internal static string Evaluate(string input)
        {
            bool hasOperator;
            return Evaluate(input, out hasOperator);
        }

        internal static string Evaluate(string input, out bool hasOperator)
        {
            if (input.Contains("\0")) throw new FormatException("算式中包含无法识别的字符。");
            if (input.Length > 300) throw new FormatException("算式最多支持 300 个字符。");
            var parser = new Parser(Normalize(input));
            double value = parser.Expression();
            hasOperator = parser.HasBinaryOperator;
            if (parser.Peek() != '\0') throw new FormatException("无法识别的字符或缺少运算符。");
            if (double.IsInfinity(value) || double.IsNaN(value)) throw new FormatException("结果超出范围或没有实数结果。");
            return value.ToString("G15", CultureInfo.InvariantCulture);
        }

        private static string Normalize(string input)
        {
            var characters = input.ToCharArray();
            for (int i = 0; i < characters.Length; i++)
            {
                char character = characters[i];
                if (character >= '！' && character <= '～') character = (char)(character - 0xFEE0);
                switch (character)
                {
                    case 'x': case 'X': case '×': character = '*'; break;
                    case '÷': character = '/'; break;
                    case '−': character = '-'; break;
                }
                characters[i] = character;
            }
            return new string(characters);
        }

        private sealed class Parser
        {
            private readonly string text;
            private int position;
            internal bool HasBinaryOperator { get; private set; }
            internal Parser(string text) { this.text = text; }

            internal char Peek()
            {
                while (position < text.Length && char.IsWhiteSpace(text[position])) position++;
                return position == text.Length ? '\0' : text[position];
            }

            private bool Take(char ch)
            {
                if (Peek() != ch) return false;
                position++;
                return true;
            }

            private bool TakeBinary(char op)
            {
                if (!Take(op)) return false;
                HasBinaryOperator = true;
                return true;
            }

            internal double Expression()
            {
                double value = Product();
                while (true)
                {
                    if (TakeBinary('+')) value += Product();
                    else if (TakeBinary('-')) value -= Product();
                    else return value;
                }
            }

            private double Product()
            {
                double value = Unary();
                while (true)
                {
                    if (TakeBinary('*')) value *= Unary();
                    else if (TakeBinary('/')) value /= Divisor();
                    else if (TakeBinary('%')) value %= Divisor();
                    else return value;
                }
            }

            private double Divisor()
            {
                double divisor = Unary();
                if (divisor == 0) throw new FormatException("除数不能为零。");
                return divisor;
            }

            private double Unary()
            {
                if (Take('+')) return Unary();
                if (Take('-')) return -Unary();
                double value = Primary();
                return TakeBinary('^') ? Math.Pow(value, Unary()) : value;
            }

            private double Primary()
            {
                if (Take('('))
                {
                    double result = Expression();
                    if (!Take(')')) throw new FormatException("缺少右括号。");
                    return result;
                }
                Peek();
                int start = position;
                while (position < text.Length && ((text[position] >= '0' && text[position] <= '9') || text[position] == '.')) position++;
                if (position > start && position < text.Length && (text[position] == 'e' || text[position] == 'E'))
                {
                    position++;
                    if (position < text.Length && (text[position] == '+' || text[position] == '-')) position++;
                    while (position < text.Length && text[position] >= '0' && text[position] <= '9') position++;
                }
                double number;
                if (double.TryParse(text.Substring(start, position - start), NumberStyles.Float, CultureInfo.InvariantCulture, out number))
                    return number;
                throw new FormatException("请输入数字或括号中的算式。");
            }
        }
    }

    internal sealed class TranslationLanguage
    {
        internal readonly string Code;
        internal readonly string Name;
        private TranslationLanguage(string code, string name) { Code = code; Name = name; }

        internal static readonly TranslationLanguage[] All = {
            new TranslationLanguage("auto", "自动（中英互译）"),
            new TranslationLanguage("zh-CN", "简体中文"),
            new TranslationLanguage("en", "英语"),
            new TranslationLanguage("ja", "日语"),
            new TranslationLanguage("ko", "韩语"),
            new TranslationLanguage("fr", "法语"),
            new TranslationLanguage("de", "德语"),
            new TranslationLanguage("es", "西班牙语"),
            new TranslationLanguage("ru", "俄语"),
            new TranslationLanguage("it", "意大利语"),
            new TranslationLanguage("pt", "葡萄牙语"),
            new TranslationLanguage("ar", "阿拉伯语"),
            new TranslationLanguage("th", "泰语"),
            new TranslationLanguage("vi", "越南语")
        };

        internal static TranslationLanguage Find(string code)
        {
            return All.FirstOrDefault(language => language.Code == code) ?? All[0];
        }
    }

    internal static class Translator
    {
        private static readonly HttpClient Client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };

        internal static string[] Pair(string input, Preferences preferences)
        {
            string source = TranslationLanguage.Find(preferences.SourceLanguage).Code;
            string target = TranslationLanguage.Find(preferences.TargetLanguage).Code;
            if (source == "auto") source = input.Any(ch => ch >= '\u3400' && ch <= '\u9fff') ? "zh-CN" : "en";
            if (target == "auto") target = source == "zh-CN" ? "en" : "zh-CN";
            return new[] { source, target };
        }

        internal static async Task<string> Translate(string input, string[] pair, CancellationToken token)
        {
            if (pair[0] == pair[1]) throw new InvalidOperationException("请选择不同的原文和目标语言。");
            if (Encoding.UTF8.GetByteCount(input) > 500) throw new InvalidOperationException("原文最多支持 500 字节（约 166 个汉字）。");
            string url = "https://api.mymemory.translated.net/get?q=" + Uri.EscapeDataString(input)
                + "&langpair=" + Uri.EscapeDataString(string.Join("|", pair));
            string json = null;
            string fallback = null;
            try { json = await ReadWithWindows(url, token).ConfigureAwait(false); }
            catch (HttpRequestException ex)
            {
                var credentialError = ex.GetBaseException() as System.ComponentModel.Win32Exception;
                string node = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "nodejs", "node.exe");
                if (credentialError == null || credentialError.NativeErrorCode != unchecked((int)0x8009030E) ||
                    !File.Exists(node)) throw;
                fallback = node;
            }
            if (fallback != null) json = await ReadWithNode(fallback, url, token).ConfigureAwait(false);

            token.ThrowIfCancellationRequested();
            TranslationResponse result;
            try { result = new JavaScriptSerializer().Deserialize<TranslationResponse>(json); }
            catch (ArgumentException ex) { throw new HttpRequestException("翻译服务返回了无法解析的响应。", ex); }
            catch (InvalidOperationException ex) { throw new HttpRequestException("翻译服务返回了无法解析的响应。", ex); }
            if (result != null && result.responseStatus == 429)
                throw new InvalidOperationException("翻译额度已用完，请稍后再试。");
            if (result == null || result.responseStatus != 200 || result.responseData == null ||
                string.IsNullOrWhiteSpace(result.responseData.translatedText))
                throw new InvalidOperationException("未取得译文，请检查语言设置后重试。");
            return WebUtility.HtmlDecode(result.responseData.translatedText);
        }

        private static async Task<string> ReadWithWindows(string url, CancellationToken token)
        {
            using (HttpResponseMessage response = await Client.GetAsync(url, token).ConfigureAwait(false))
            {
                if ((int)response.StatusCode == 429)
                    throw new InvalidOperationException("翻译额度已用完，请稍后再试。");
                response.EnsureSuccessStatusCode();
                return await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            }
        }

        // Use an existing system installation of Node.js only if Windows cannot create TLS credentials.
        // The request goes through stdin instead of including the user's text in the process arguments.
        private const string NodeRequest = @"
const fs = require('node:fs');
const url = fs.readFileSync(0, 'utf8').trim();
fetch(url, { signal: AbortSignal.timeout(10000) }).then(async response => {
    if (response.status === 429) {
        process.stdout.write(JSON.stringify({ responseStatus: 429 }));
        return;
    }
    if (!response.ok) throw new Error('Translation request failed');
    process.stdout.write(await response.text());
}).catch(() => { process.exitCode = 1; });";

        private static async Task<string> ReadWithNode(string node, string url, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var options = new ProcessStartInfo(node, "-e \"" + NodeRequest + "\"")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
                RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8
            };
            options.EnvironmentVariables.Remove("NODE_OPTIONS");
            options.EnvironmentVariables.Remove("NODE_TLS_REJECT_UNAUTHORIZED");

            using (var process = Process.Start(options))
            using (token.Register(() =>
            {
                try { if (!process.HasExited) process.Kill(); }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
            }))
            {
                process.StandardInput.WriteLine(url);
                process.StandardInput.Close();
                string json = await process.StandardOutput.ReadToEndAsync().ConfigureAwait(false);
                process.WaitForExit();
                token.ThrowIfCancellationRequested();
                if (process.ExitCode != 0) throw new HttpRequestException("翻译请求失败。");
                return json;
            }
        }

        public sealed class TranslationResponse
        {
            public int responseStatus { get; set; }
            public TranslationData responseData { get; set; }
        }

        public sealed class TranslationData
        {
            public string translatedText { get; set; }
        }
    }
}




