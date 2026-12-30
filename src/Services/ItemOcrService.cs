using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace RaidCommand.Services;

public sealed record OcrRect(double X, double Y, double W, double H);
public sealed record OcrWordBox(string Text, OcrRect Bounds);
public sealed record OcrLineBox(string Text, OcrRect Bounds, IReadOnlyList<OcrWordBox> Words);

public sealed record ItemCardInfo(
    string Id,
    string Name,
    string ShortName,
    string Icon,
    int FleaPrice,
    int Avg24h,
    double Change48h,
    int TraderPrice,
    string TraderName,
    int PricePerSlot,
    int Width,
    int Height,
    double Weight,
    bool IsKappa,
    List<string> NeededForHideout,
    List<string> NeededForQuests,
    string OcrText,
    double MatchScore,
    int BasePrice = 0,
    string Verdict = "",
    string VerdictTone = "neutral",
    string AmmoInfo = "",
    int FleaFee = 0,
    int NetFleaPrice = 0,
    string TopBarter = "",
    List<string>? NeededBySquad = null);

public sealed class ItemOcrService
{
    private sealed record BarterHint(string TraderId, int Level, string RewardItemId, int RewardCount, List<(string ItemId, int Count)> Reqs);

    private sealed class CachedItem
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string NameNorm { get; set; } = "";
        public string NameEn { get; set; } = "";
        public string NameEnNorm { get; set; } = "";
        public string ShortName { get; set; } = "";
        public string ShortNorm { get; set; } = "";
        public int Flea { get; set; }
        public int Avg24h { get; set; }
        public int BasePrice { get; set; }
        public bool NoFlea { get; set; }
        public double Change { get; set; }
        public int TraderPrice { get; set; }
        public string TraderId { get; set; } = "";
        public string Icon { get; set; } = "";
        public int W { get; set; } = 1;
        public int H { get; set; } = 1;
        public double Wt { get; set; }
    }

    private sealed record HideoutNeed(string StationId, string StationName, int Level, int Count);

    private readonly List<CachedItem> _items = new();
    private readonly Dictionary<string, CachedItem> _itemsById = new();
    private readonly Dictionary<string, string> _traders = new();
    private readonly HashSet<string> _kappaIds = new();
    private readonly Dictionary<string, List<HideoutNeed>> _hideoutByItem = new();
    private readonly Dictionary<string, List<(string taskId, string taskName)>> _questByItem = new();
    private readonly Dictionary<string, string> _ammoInfoByItem = new();
    private readonly Dictionary<string, List<BarterHint>> _bartersByReqItem = new();
    private Dictionary<string, List<string>> _squadNeedsByItem = new();
    private readonly object _lock = new();
    private string _loadedMode = "";
    private DateTime _loadedItemsWriteUtc = DateTime.MinValue;
    private DateTime _loadedTasksWriteUtc = DateTime.MinValue;
    private DateTime _loadedHideoutWriteUtc = DateTime.MinValue;
    private DateTime _loadedAmmoWriteUtc = DateTime.MinValue;
    private DateTime _loadedBartersWriteUtc = DateTime.MinValue;

    private static OcrEngine? _ruEngine;
    private static OcrEngine? _enEngine;
    private static readonly SemaphoreSlim _ocrGate = new(1, 1);

    internal static bool IsOcrAvailable => _ruEngine != null || _enEngine != null;

    static ItemOcrService()
    {
        try
        {
            var ru = new Language("ru");
            if (OcrEngine.IsLanguageSupported(ru))
                _ruEngine = OcrEngine.TryCreateFromLanguage(ru);
        }
        catch { }
        try
        {
            var en = new Language("en-US");
            if (OcrEngine.IsLanguageSupported(en))
                _enEngine = OcrEngine.TryCreateFromLanguage(en);
        }
        catch { }
        try
        {
            _ruEngine ??= OcrEngine.TryCreateFromUserProfileLanguages();
        }
        catch { }
    }

    internal static IReadOnlyList<string> GetAvailableLanguages()
    {
        var langs = new List<string>();
        if (_ruEngine != null) langs.Add(_ruEngine.RecognizerLanguage.LanguageTag);
        if (_enEngine != null && !string.Equals(_enEngine.RecognizerLanguage.LanguageTag, _ruEngine?.RecognizerLanguage.LanguageTag, StringComparison.OrdinalIgnoreCase))
            langs.Add(_enEngine.RecognizerLanguage.LanguageTag);
        return langs;
    }

    public static string GetStatusText()
    {
        var langs = GetAvailableLanguages();
        return langs.Count > 0 ? $"Windows OCR готов ({string.Join(", ", langs)})" : "Windows OCR недоступен";
    }

    public void UpdateSquadNeeds(Dictionary<string, List<string>>? needsByItem)
    {
        var clean = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        if (needsByItem != null)
        {
            int count = 0;
            foreach (var (itemId, reasons) in needsByItem)
            {
                if (count >= 400) break;
                if (string.IsNullOrWhiteSpace(itemId) || reasons == null || reasons.Count == 0) continue;
                var list = reasons
                    .Where(r => !string.IsNullOrWhiteSpace(r))
                    .Select(r => r.Trim())
                    .Select(r => r.Length > 90 ? r[..90] : r)
                    .Distinct(StringComparer.Ordinal)
                    .Take(4)
                    .ToList();
                if (list.Count > 0)
                {
                    clean[itemId.Trim()] = list;
                    count++;
                }
            }
        }
        lock (_lock)
        {
            _squadNeedsByItem = clean;
        }
    }

    public void Invalidate(string? mode = null)
    {
        lock (_lock)
        {
            if (string.IsNullOrEmpty(mode) || string.Equals(_loadedMode, mode, StringComparison.OrdinalIgnoreCase))
            {
                _loadedMode = "";
                _items.Clear();
                _itemsById.Clear();
                _traders.Clear();
                _kappaIds.Clear();
                _hideoutByItem.Clear();
                _questByItem.Clear();
                _ammoInfoByItem.Clear();
                _bartersByReqItem.Clear();
                _loadedItemsWriteUtc = DateTime.MinValue;
                _loadedTasksWriteUtc = DateTime.MinValue;
                _loadedHideoutWriteUtc = DateTime.MinValue;
                _loadedAmmoWriteUtc = DateTime.MinValue;
                _loadedBartersWriteUtc = DateTime.MinValue;
            }
        }
    }

    private static DateTime GetWriteUtc(string path)
    {
        try { return File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue; }
        catch { return DateTime.MinValue; }
    }

    public void EnsureLoaded(string cacheDir, string mode)
    {
        lock (_lock)
        {
            var dir = Path.Combine(cacheDir, mode);
            if (!Directory.Exists(dir)) return;

            var itPath = Path.Combine(dir, "items.json");
            var tkPath = Path.Combine(dir, "tasks.json");
            var hdPath = Path.Combine(dir, "hideout.json");
            var amPath = Path.Combine(dir, "ammo.json");
            var btPath = Path.Combine(dir, "barters.json");

            var itTs = GetWriteUtc(itPath);
            var tkTs = GetWriteUtc(tkPath);
            var hdTs = GetWriteUtc(hdPath);
            var amTs = GetWriteUtc(amPath);
            var btTs = GetWriteUtc(btPath);

            if (_loadedMode == mode && _items.Count > 0 &&
                itTs == _loadedItemsWriteUtc &&
                tkTs == _loadedTasksWriteUtc &&
                hdTs == _loadedHideoutWriteUtc &&
                amTs == _loadedAmmoWriteUtc &&
                btTs == _loadedBartersWriteUtc)
                return;

            _items.Clear();
            _itemsById.Clear();
            _traders.Clear();
            _kappaIds.Clear();
            _hideoutByItem.Clear();
            _questByItem.Clear();
            _ammoInfoByItem.Clear();
            _bartersByReqItem.Clear();

            try
            {
                var trPath = Path.Combine(dir, "traders.json");
                if (File.Exists(trPath))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(trPath));
                    foreach (var p in doc.RootElement.EnumerateObject())
                        _traders[p.Name] = p.Value.TryGetProperty("name", out var n) ? (n.GetString() ?? "") : "";
                }

                var metaPath = Path.Combine(dir, "meta.json");
                if (File.Exists(metaPath))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(metaPath));
                    if (doc.RootElement.TryGetProperty("collectorItems", out var ci))
                        foreach (var el in ci.EnumerateArray())
                            if (el.GetString() is string sid) _kappaIds.Add(sid);
                }

                if (File.Exists(hdPath))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(hdPath));
                    foreach (var st in doc.RootElement.EnumerateArray())
                    {
                        var stId = st.TryGetProperty("id", out var sidEl) ? (sidEl.GetString() ?? "") : "";
                        var stName = st.TryGetProperty("name", out var sn) ? (sn.GetString() ?? "") : "";
                        if (!st.TryGetProperty("levels", out var lvs)) continue;
                        foreach (var lv in lvs.EnumerateArray())
                        {
                            var lvNum = lv.TryGetProperty("level", out var ln) ? ln.GetInt32() : 0;
                            if (!lv.TryGetProperty("items", out var its)) continue;
                            foreach (var ir in its.EnumerateArray())
                            {
                                var iid = ir.TryGetProperty("item", out var ii) ? (ii.GetString() ?? "") : "";
                                var cnt = ir.TryGetProperty("count", out var cc) ? cc.GetInt32() : 1;
                                if (string.IsNullOrEmpty(iid)) continue;
                                if (!_hideoutByItem.TryGetValue(iid, out var list))
                                {
                                    list = new List<HideoutNeed>();
                                    _hideoutByItem[iid] = list;
                                }
                                list.Add(new HideoutNeed(stId, stName, lvNum, cnt));
                            }
                        }
                    }
                }

                if (File.Exists(tkPath))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(tkPath));
                    foreach (var p in doc.RootElement.EnumerateObject())
                    {
                        var tid = p.Name;
                        var tname = p.Value.TryGetProperty("name", out var tn) ? (tn.GetString() ?? "") : "";
                        if (!p.Value.TryGetProperty("objs", out var objs)) continue;
                        foreach (var ob in objs.EnumerateArray())
                        {
                            if (!ob.TryGetProperty("items", out var its)) continue;
                            foreach (var it in its.EnumerateArray())
                            {
                                if (it.GetString() is not string iid || string.IsNullOrEmpty(iid)) continue;
                                if (!_questByItem.TryGetValue(iid, out var list))
                                {
                                    list = new List<(string, string)>();
                                    _questByItem[iid] = list;
                                }
                                if (list.All(x => x.taskId != tid))
                                    list.Add((tid, tname));
                            }
                        }
                    }
                }

                if (File.Exists(amPath))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(amPath));
                    if (doc.RootElement.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var el in doc.RootElement.EnumerateArray())
                        {
                            var aid = el.TryGetProperty("id", out var idEl) ? (idEl.GetString() ?? "") : "";
                            if (string.IsNullOrEmpty(aid)) continue;
                            var dmg = el.TryGetProperty("dmg", out var dEl) ? dEl.GetInt32() : 0;
                            var pen = el.TryGetProperty("pen", out var pEl) ? pEl.GetInt32() : 0;
                            var cls = pen >= 50 ? 6 : pen >= 40 ? 5 : pen >= 30 ? 4 : pen >= 20 ? 3 : pen >= 10 ? 2 : 1;
                            _ammoInfoByItem[aid] = $"Урон {dmg} · Проб {pen} · кл.{cls}";
                        }
                    }
                }

                if (File.Exists(itPath))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(itPath));
                    foreach (var p in doc.RootElement.EnumerateObject())
                    {
                        var v = p.Value;
                        var n = v.TryGetProperty("n", out var np) ? (np.GetString() ?? "") : "";
                        var s = v.TryGetProperty("s", out var sp) ? (sp.GetString() ?? "") : "";
                        var en = v.TryGetProperty("en", out var enp) ? (enp.GetString() ?? "") : "";
                        var ci = new CachedItem
                        {
                            Id = p.Name,
                            Name = n,
                            NameNorm = Normalize(n),
                            NameEn = en,
                            NameEnNorm = Normalize(en),
                            ShortName = s,
                            ShortNorm = Normalize(s),
                            Flea = v.TryGetProperty("p", out var pp) ? pp.GetInt32() : 0,
                            Avg24h = v.TryGetProperty("p24", out var p24) ? p24.GetInt32() : 0,
                            BasePrice = v.TryGetProperty("bp0", out var bp0) ? bp0.GetInt32() : 0,
                            NoFlea = v.TryGetProperty("nf", out var nf) && nf.ValueKind == JsonValueKind.True,
                            Change = v.TryGetProperty("ch", out var ch) ? ch.GetDouble() : 0,
                            TraderPrice = v.TryGetProperty("t", out var tp) ? tp.GetInt32() : 0,
                            TraderId = v.TryGetProperty("ti", out var ti) ? (ti.GetString() ?? "") : "",
                            Icon = v.TryGetProperty("ic", out var ic) ? (ic.GetString() ?? "") : "",
                            W = Math.Max(1, v.TryGetProperty("w", out var wp) ? wp.GetInt32() : 1),
                            H = Math.Max(1, v.TryGetProperty("h", out var hp) ? hp.GetInt32() : 1),
                            Wt = v.TryGetProperty("wt", out var wtp) ? wtp.GetDouble() : 0
                        };
                        _items.Add(ci);
                        _itemsById[ci.Id] = ci;
                    }
                }

                if (File.Exists(btPath))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(btPath));
                    if (doc.RootElement.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var el in doc.RootElement.EnumerateArray())
                        {
                            var trId = el.TryGetProperty("tr", out var trEl) ? (trEl.GetString() ?? "") : "";
                            var lvl = el.TryGetProperty("lvl", out var lvEl) ? lvEl.GetInt32() : 1;
                            if (!el.TryGetProperty("off", out var offEl) || offEl.ValueKind != JsonValueKind.Object) continue;
                            var rewId = offEl.TryGetProperty("id", out var rIdEl) ? (rIdEl.GetString() ?? "") : "";
                            var rewCnt = offEl.TryGetProperty("c", out var rCEl) ? Math.Max(1, rCEl.GetInt32()) : 1;
                            if (string.IsNullOrEmpty(rewId)) continue;
                            if (!el.TryGetProperty("req", out var reqEl) || reqEl.ValueKind != JsonValueKind.Array) continue;
                            var reqs = new List<(string ItemId, int Count)>();
                            foreach (var r in reqEl.EnumerateArray())
                            {
                                var rid = r.TryGetProperty("id", out var riEl) ? (riEl.GetString() ?? "") : "";
                                var rc = r.TryGetProperty("c", out var rcEl) ? Math.Max(1, rcEl.GetInt32()) : 1;
                                if (!string.IsNullOrEmpty(rid)) reqs.Add((rid, rc));
                            }
                            if (reqs.Count == 0) continue;
                            var hint = new BarterHint(trId, lvl, rewId, rewCnt, reqs);
                            foreach (var (rid, _) in reqs.DistinctBy(x => x.ItemId))
                            {
                                if (!_bartersByReqItem.TryGetValue(rid, out var bl))
                                {
                                    bl = new List<BarterHint>();
                                    _bartersByReqItem[rid] = bl;
                                }
                                bl.Add(hint);
                            }
                        }
                    }
                }

                _loadedMode = mode;
                _loadedItemsWriteUtc = itTs;
                _loadedTasksWriteUtc = tkTs;
                _loadedHideoutWriteUtc = hdTs;
                _loadedAmmoWriteUtc = amTs;
                _loadedBartersWriteUtc = btTs;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"ItemOcrService.EnsureLoaded failed: {ex.Message}");
            }
        }
    }

    public const string NotEftForegroundMessage = "Окно Escape from Tarkov не активно — F7 работает только поверх игры";

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    private static bool IsSelfForegroundWithEftRunning()
    {
        try
        {
            var hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return false;
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid != (uint)Environment.ProcessId) return false;
            var procs = System.Diagnostics.Process.GetProcessesByName("EscapeFromTarkov");
            bool any = procs.Length > 0;
            foreach (var p in procs) p.Dispose();
            return any;
        }
        catch { return false; }
    }

    public async Task<(ItemCardInfo? card, string rawOcr)> CaptureAndRecognizeAsync(
        string cacheDir, string mode, ModeProgress progressSnapshot, Point cursor)
    {
        // Privacy guard: never capture desktop apps, browsers, chats or passwords outside active EFT window
        if (!ScreenSyncService.IsEftForegroundWindow(out _) && !IsSelfForegroundWithEftRunning())
            return (null, NotEftForegroundMessage);

        EnsureLoaded(cacheDir, mode);
        var bounds = System.Windows.Forms.Screen.FromPoint(cursor).Bounds;

        // Capture tooltip region around cursor (expanded for long RU item names and 1440p/4K)
        int capW = Math.Min(560, bounds.Width);
        int capH = Math.Min(190, bounds.Height);
        int capX = Math.Clamp(cursor.X - 110, bounds.Left, bounds.Right - capW);
        int capY = Math.Clamp(cursor.Y - 115, bounds.Top, bounds.Bottom - capH);

        using var bmp = new Bitmap(capW, capH, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.CopyFromScreen(capX, capY, 0, 0, new Size(capW, capH));
        }

        // Upscale 2x + boost contrast for crisp game tooltip OCR
        using var scaled = new Bitmap(capW * 2, capH * 2, PixelFormat.Format32bppArgb);
        using (var g2 = Graphics.FromImage(scaled))
        {
            g2.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            g2.DrawImage(bmp, 0, 0, scaled.Width, scaled.Height);
        }

        var text = await RunOcrAsync(scaled);
        if (string.IsNullOrWhiteSpace(text))
            return (null, "");

        var card = MatchItemByText(text, progressSnapshot);
        return (card, text);
    }

    public ItemCardInfo? MatchItemByText(string rawText, ModeProgress progressSnapshot)
    {
        progressSnapshot ??= new ModeProgress();
        progressSnapshot.EnsureNonNull();

        var lines = rawText.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(Normalize)
            .Where(l => l.Length >= 2)
            .ToList();

        var fullNorm = Normalize(rawText);
        var paddedFull = " " + fullNorm + " ";
        if (lines.Count == 0 && fullNorm.Length < 2) return null;

        CachedItem? best = null;
        double bestRankScore = 0;

        lock (_lock)
        {
            foreach (var it in _items)
            {
                if (it.NameNorm.Length < 2 && it.NameEnNorm.Length < 2) continue;
                double score = 0;

                if (it.NameNorm.Length >= 4 && paddedFull.Contains(" " + it.NameNorm + " ", StringComparison.Ordinal))
                    score = 1.0 + Math.Min(0.4, it.NameNorm.Length * 0.01);
                else if (it.NameEnNorm.Length >= 4 && paddedFull.Contains(" " + it.NameEnNorm + " ", StringComparison.Ordinal))
                    score = 1.0 + Math.Min(0.4, it.NameEnNorm.Length * 0.01);
                else if (it.ShortNorm.Length >= 3 && lines.Any(l => l == it.ShortNorm))
                    score = 0.96;
                else if (it.ShortNorm.Length >= 3 && lines.Any(l => l.StartsWith(it.ShortNorm + " ")))
                    score = 0.90;
                else
                {
                    foreach (var line in lines)
                    {
                        if (line.Length < 3) continue;
                        if (it.NameNorm.Length >= 2)
                        {
                            var s = TokenSimilarity(line, it.NameNorm);
                            if (s > score) score = s;
                        }
                        if (it.NameEnNorm.Length >= 2)
                        {
                            var se = TokenSimilarity(line, it.NameEnNorm);
                            if (se > score) score = se;
                        }
                        if (it.ShortNorm.Length >= 3)
                        {
                            var ss = TokenSimilarity(line, it.ShortNorm) * 0.82;
                            if (ss > score) score = ss;
                        }
                    }
                }

                if (score > bestRankScore)
                {
                    bestRankScore = score;
                    best = it;
                }
            }

            if (best == null || bestRankScore < 0.48) return null;

            var clampedScore = Math.Clamp(bestRankScore, 0.0, 1.0);
            var slots = Math.Max(1, best.W * best.H);
            var bestVal = Math.Max(best.Flea, best.TraderPrice);
            var traderName = _traders.TryGetValue(best.TraderId, out var tn) ? tn : "";

            // Only show unbuilt hideout levels
            var hideoutList = new List<string>();
            if (_hideoutByItem.TryGetValue(best.Id, out var hl))
            {
                hideoutList = hl
                    .Where(h => h.Level > progressSnapshot.HideoutLevels.GetValueOrDefault(h.StationId, 0))
                    .Select(h => $"{h.StationName} ур.{h.Level} (×{h.Count})")
                    .Take(4)
                    .ToList();
            }

            // Only show not-completed quests
            var questList = new List<string>();
            bool hasActiveQuest = false;
            if (_questByItem.TryGetValue(best.Id, out var ql))
            {
                var pending = ql.Where(x => !progressSnapshot.CompletedTasks.Contains(x.taskId)).ToList();
                hasActiveQuest = pending.Any(x => progressSnapshot.ActiveTasks.Contains(x.taskId));
                questList = pending
                    .OrderByDescending(x => progressSnapshot.ActiveTasks.Contains(x.taskId))
                    .Select(x => progressSnapshot.ActiveTasks.Contains(x.taskId) ? $"★ {x.taskName}" : x.taskName)
                    .Take(4)
                    .ToList();
            }

            bool isKappa = _kappaIds.Contains(best.Id);
            bool kappaNeeded = isKappa && !progressSnapshot.KappaFound.GetValueOrDefault(best.Id, false);
            var ammoInfo = _ammoInfoByItem.TryGetValue(best.Id, out var ai) ? ai : "";
            var squadNeedList = _squadNeedsByItem.TryGetValue(best.Id, out var snl) ? new List<string>(snl) : new List<string>();
            int fleaFee = best.NoFlea ? 0 : EstimateFleaFee(best.BasePrice, best.Flea);
            int netFlea = best.NoFlea || best.Flea <= 0 ? 0 : Math.Max(0, best.Flea - fleaFee);
            var topBarter = FindTopBarter(best.Id);

            var (verdict, verdictTone) = ComputeVerdict(
                kappaNeeded, hasActiveQuest, questList.Count > 0, hideoutList.Count > 0,
                squadNeedList.Count > 0, netFlea, best.TraderPrice, best.NoFlea);

            return new ItemCardInfo(
                best.Id, best.Name, best.ShortName, best.Icon,
                best.Flea, best.Avg24h, best.Change,
                best.TraderPrice, traderName, bestVal / slots,
                best.W, best.H, best.Wt,
                isKappa,
                hideoutList, questList,
                rawText.Trim(), Math.Round(clampedScore, 2),
                best.BasePrice, verdict, verdictTone, ammoInfo,
                fleaFee, netFlea, topBarter, squadNeedList);
        }
    }

    public static int EstimateFleaFee(int basePrice, int fleaPrice)
    {
        if (fleaPrice <= 0) return 0;
        if (basePrice <= 0) return (int)Math.Round(fleaPrice * 0.12);
        double po = Math.Log10((double)fleaPrice / basePrice);
        double vr = fleaPrice >= basePrice ? Math.Pow(4.0, Math.Clamp(po, 0, 3)) : 1.0;
        double fee = basePrice * 0.05 * Math.Pow(4.0, Math.Clamp(-po, 0, 3)) + fleaPrice * 0.05 * vr;
        return (int)Math.Clamp(Math.Round(fee), 0, Math.Round(fleaPrice * 0.75));
    }

    private string FindTopBarter(string itemId)
    {
        if (!_bartersByReqItem.TryGetValue(itemId, out var barters) || barters.Count == 0)
            return "";

        string bestText = "";
        int bestRank = int.MinValue;
        foreach (var b in barters)
        {
            if (!_itemsById.TryGetValue(b.RewardItemId, out var rew)) continue;
            int rewUnit = Math.Max(rew.Flea > 0 ? rew.Flea : rew.Avg24h, rew.TraderPrice);
            int rewPrice = rewUnit * b.RewardCount;
            if (rewPrice <= 15_000) continue;

            int reqCost = 0;
            bool unknownCost = false;
            foreach (var (rid, rc) in b.Reqs)
            {
                if (_itemsById.TryGetValue(rid, out var ri))
                {
                    int rp = ri.Flea > 0 ? ri.Flea : (ri.Avg24h > 0 ? ri.Avg24h : ri.TraderPrice);
                    reqCost += rp * rc;
                }
                else
                {
                    unknownCost = true;
                }
            }

            int gain = rewPrice - reqCost;
            bool worthwhile = gain > 0 || (unknownCost && rewPrice > 80_000) || (b.Reqs.Count == 1 && rewPrice > 100_000);
            if (!worthwhile) continue;

            int rank = gain > 0 ? gain : rewPrice / 4;
            if (rank > bestRank)
            {
                bestRank = rank;
                var trName = _traders.TryGetValue(b.TraderId, out var tn) && !string.IsNullOrEmpty(tn) ? tn : "Торговец";
                var rName = !string.IsNullOrEmpty(rew.ShortName) ? rew.ShortName : rew.Name;
                var qty = b.RewardCount > 1 ? $" ×{b.RewardCount}" : "";
                bestText = $"{trName} Ур.{b.Level} → {rName}{qty} (~{rewPrice:N0} ₽)";
            }
        }
        return bestText;
    }

    private static (string text, string tone) ComputeVerdict(
        bool kappaNeeded, bool hasActiveQuest, bool hasAnyQuest, bool neededHideout,
        bool hasSquadNeed, int netFleaPrice, int traderPrice, bool noFlea)
    {
        if (kappaNeeded) return ("ОСТАВИТЬ (Каппа)", "keep");
        if (hasActiveQuest) return ("ОСТАВИТЬ (активн. квест)", "keep");
        if (hasSquadNeed) return ("НУЖНО ДРУГУ", "squad");
        if (hasAnyQuest) return ("ОСТАВИТЬ (квест)", "keep");
        if (neededHideout) return ("ОСТАВИТЬ (убежище)", "keep");

        if (!noFlea && netFleaPrice > 0 && netFleaPrice > traderPrice + 1500)
        {
            return traderPrice > 0
                ? ($"БАРАХОЛКА (+{netFleaPrice - traderPrice:N0} ₽ чист.)", "flea")
                : ("НА БАРАХОЛКУ", "flea");
        }

        if (traderPrice > 0)
        {
            var diff = netFleaPrice > 0 ? traderPrice - netFleaPrice : 0;
            return diff > 0
                ? ($"ТОРГОВЦУ (+{diff:N0} ₽ к чист.)", "trader")
                : ("ТОРГОВЦУ", "trader");
        }

        if (!noFlea && netFleaPrice > 0)
            return ("НА БАРАХОЛКУ", "flea");

        return ("ПО СИТУАЦИИ", "neutral");
    }

    private static List<OcrLineBox> ExtractLines(OcrResult? result)
    {
        var list = new List<OcrLineBox>();
        if (result?.Lines == null) return list;

        foreach (var line in result.Lines)
        {
            if (string.IsNullOrWhiteSpace(line.Text)) continue;
            var words = new List<OcrWordBox>();
            double minX = double.MaxValue, minY = double.MaxValue;
            double maxX = double.MinValue, maxY = double.MinValue;
            foreach (var w in line.Words)
            {
                if (string.IsNullOrWhiteSpace(w.Text)) continue;
                var r = w.BoundingRect;
                words.Add(new OcrWordBox(w.Text, new OcrRect(r.X, r.Y, r.Width, r.Height)));
                if (r.X < minX) minX = r.X;
                if (r.Y < minY) minY = r.Y;
                if (r.X + r.Width > maxX) maxX = r.X + r.Width;
                if (r.Y + r.Height > maxY) maxY = r.Y + r.Height;
            }
            if (words.Count == 0) continue;
            list.Add(new OcrLineBox(line.Text, new OcrRect(minX, minY, Math.Max(0, maxX - minX), Math.Max(0, maxY - minY)), words));
        }
        return list;
    }

    internal static async Task<(List<OcrLineBox> RuLines, List<OcrLineBox> EnLines)> RecognizeLinesSplitAsync(
        Bitmap bmp, bool runRu = true, bool runEn = true)
    {
        var ruLines = new List<OcrLineBox>();
        var enLines = new List<OcrLineBox>();
        var ru = runRu ? _ruEngine : null;
        var en = runEn && _enEngine != null &&
                 !string.Equals(_enEngine.RecognizerLanguage.LanguageTag, ru?.RecognizerLanguage.LanguageTag, StringComparison.OrdinalIgnoreCase)
            ? _enEngine
            : null;
        if (ru == null && en == null) return (ruLines, enLines);

        await _ocrGate.WaitAsync().ConfigureAwait(false);
        try
        {
            using var ms = new MemoryStream();
            bmp.Save(ms, ImageFormat.Png);
            var pngBytes = ms.ToArray();

            using var ras = new InMemoryRandomAccessStream();
            using (var writer = new Windows.Storage.Streams.DataWriter(ras.GetOutputStreamAt(0)))
            {
                writer.WriteBytes(pngBytes);
                await writer.StoreAsync().AsTask().ConfigureAwait(false);
                await writer.FlushAsync().AsTask().ConfigureAwait(false);
                writer.DetachStream();
            }
            ras.Seek(0);

            var decoder = await BitmapDecoder.CreateAsync(ras);
            using var softBmp = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);

            if (ru != null)
            {
                var r1 = await ru.RecognizeAsync(softBmp);
                ruLines.AddRange(ExtractLines(r1));
            }
            if (en != null)
            {
                var r2 = await en.RecognizeAsync(softBmp);
                enLines.AddRange(ExtractLines(r2));
            }
        }
        finally
        {
            _ocrGate.Release();
        }
        return (ruLines, enLines);
    }

    internal static async Task<List<OcrLineBox>> RecognizeLinesAsync(Bitmap bmp, bool runRu = true, bool runEn = true)
    {
        var (ru, en) = await RecognizeLinesSplitAsync(bmp, runRu, runEn).ConfigureAwait(false);
        if (en.Count == 0) return ru;
        if (ru.Count == 0) return en;
        var combined = new List<OcrLineBox>(ru.Count + en.Count);
        combined.AddRange(ru);
        combined.AddRange(en);
        return combined;
    }

    private static async Task<string> RunOcrAsync(Bitmap bmp)
    {
        var lines = await RecognizeLinesAsync(bmp, runRu: true, runEn: true).ConfigureAwait(false);
        return string.Join("\n", lines.Select(l => l.Text).Where(t => !string.IsNullOrWhiteSpace(t)));
    }

    private static string Normalize(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        var clean = s.ToLowerInvariant().Replace('ё', 'е');
        clean = Regex.Replace(clean, @"[^a-zа-я0-9\s\.\-]", " ");
        clean = Regex.Replace(clean, @"\s+", " ").Trim();
        return clean;
    }

    private static string NormalizeAmmoOcrToken(string tok) =>
        Regex.Replace(tok, @"(?<=\da)[li](?=$)", "1");

    private static double TokenSimilarity(string a, string b)
    {
        if (a == b) return 1.0;
        var ta = a.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(NormalizeAmmoOcrToken).ToArray();
        var tb = b.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(NormalizeAmmoOcrToken).ToArray();
        if (ta.Length == 0 || tb.Length == 0) return 0;

        int hits = 0;
        foreach (var wa in ta)
        {
            if (wa.Length < 2) continue;
            if (tb.Any(wb => wb == wa || (!HasDigitDifference(wa, wb) && ((wa.Length >= 4 && wb.Contains(wa)) || (wb.Length >= 4 && wa.Contains(wb))))))
                hits++;
        }
        return (2.0 * hits) / (ta.Length + tb.Length);
    }

    internal static bool HasDigitDifference(string a, string b)
    {
        if (a == b) return false;
        // Allow caliber tokens with unit suffix like "762x39" vs "762x39mm"/"762x39мм"
        static bool IsCaliberUnitSuffix(string shorter, string longer) =>
            longer.StartsWith(shorter, StringComparison.Ordinal) &&
            longer.Length - shorter.Length == 2 &&
            longer.Substring(shorter.Length) is "mm" or "мм";
        if (IsCaliberUnitSuffix(a, b) || IsCaliberUnitSuffix(b, a))
            return false;
        // Avoid matching ammo variants like m855 vs m855a1 or 7n40 vs 7n39
        return a.Any(char.IsDigit) || b.Any(char.IsDigit);
    }
}
