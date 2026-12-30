using System.IO;
using System.Net.Http;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;

namespace RaidCommand.Services;

public sealed class TarkovApiService
{
    private const string BaseUrl = "https://json.tarkov.dev";
    private const string CollectorTaskId = "5c51aac186f77432ea65c552";

    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(45)
    };

    private readonly string _cacheRoot;

    private static readonly JsonSerializerOptions CompactOpts = new()
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver()
    };

    static TarkovApiService()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd($"FuckRaid/{SettingsService.AppVersion} (+personal tarkov companion)");
    }

    public TarkovApiService(string cacheRoot)
    {
        _cacheRoot = cacheRoot;
        Directory.CreateDirectory(_cacheRoot);
    }

    public string GetModeDir(string mode)
    {
        var safe = mode is "pve" or "pvp-season" ? mode : "regular";
        var dir = Path.Combine(_cacheRoot, safe);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private const int CacheSchemaVersion = 2;

    public bool HasCache(string mode)
    {
        var dir = GetModeDir(mode);
        var metaPath = Path.Combine(dir, "meta.json");
        if (!File.Exists(metaPath)
            || !File.Exists(Path.Combine(dir, "maps.json"))
            || !File.Exists(Path.Combine(dir, "loot_types.json"))
            || !File.Exists(Path.Combine(dir, "tasks.json"))
            || !File.Exists(Path.Combine(dir, "traders.json"))
            || !File.Exists(Path.Combine(dir, "items.json"))
            || !File.Exists(Path.Combine(dir, "weapons.json")))
            return false;

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(metaPath));
            if (doc.RootElement.TryGetProperty("schemaVersion", out var sv) &&
                sv.ValueKind == JsonValueKind.Number &&
                sv.GetInt32() >= CacheSchemaVersion)
                return true;
        }
        catch { }

        return false;
    }

    public async Task<string> FetchStatusAsync()
    {
        try
        {
            return await Http.GetStringAsync($"{BaseUrl}/status");
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new { error = ex.Message });
        }
    }

    public async Task<(bool ok, JsonArray points, string? error)> FetchPriceHistoryAsync(string mode, string itemId)
    {
        var safeMode = mode is "pve" or "pvp-season" ? mode : "regular";
        var cleanId = (itemId ?? "").Trim().ToLowerInvariant();
        if (cleanId.Length != 24 || cleanId.Any(c => !Uri.IsHexDigit(c)))
            return (false, new JsonArray(), "Некорректный ID предмета");

        try
        {
            using var resp = await Http.GetAsync($"{BaseUrl}/{safeMode}/prices/{cleanId}");
            if (!resp.IsSuccessStatusCode)
            {
                return (false, new JsonArray(), resp.StatusCode == System.Net.HttpStatusCode.NotFound
                    ? "Нет истории цен на барахолке для этого предмета"
                    : $"Ошибка API цен: HTTP {(int)resp.StatusCode}");
            }

            var raw = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(raw);
            var points = new JsonArray();
            if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
            {
                var list = new List<JsonElement>();
                foreach (var el in data.EnumerateArray())
                    if (el.ValueKind == JsonValueKind.Object) list.Add(el);

                foreach (var el in list.TakeLast(180))
                {
                    long ts = 0;
                    if (el.TryGetProperty("timestamp", out var tsEl))
                    {
                        if (tsEl.ValueKind == JsonValueKind.Number) ts = tsEl.GetInt64();
                        else if (tsEl.ValueKind == JsonValueKind.String && long.TryParse(tsEl.GetString(), out var parsedTs)) ts = parsedTs;
                    }
                    points.Add(new JsonObject
                    {
                        ["t"] = ts,
                        ["p"] = GetInt(el, "price"),
                        ["pMin"] = GetInt(el, "priceMin"),
                        ["oc"] = GetInt(el, "offerCount")
                    });
                }
            }
            return (true, points, null);
        }
        catch (Exception ex)
        {
            return (false, new JsonArray(), $"Нет соединения с API цен: {ex.Message}");
        }
    }

    private static async Task<string?> TryGetStringAsync(string url)
    {
        try
        {
            using var resp = await Http.GetAsync(url);
            if (!resp.IsSuccessStatusCode) return null;
            return await resp.Content.ReadAsStringAsync();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"TarkovApi optional fetch failed ({url}): {ex.Message}");
            return null;
        }
    }

    private static async Task WriteAtomicAsync(string path, string content)
    {
        var dir = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(dir);
        var tmp = path + ".tmp";
        await File.WriteAllTextAsync(tmp, content);
        File.Move(tmp, path, overwrite: true);
    }

    public async Task<object> SyncModeAsync(string mode, Action<string, int>? progress = null)
    {
        var safeMode = mode is "pve" or "pvp-season" ? mode : "regular";
        var dir = GetModeDir(safeMode);

        progress?.Invoke("Загружаю торговцев и карты (RU)...", 10);
        var tradersTask = Http.GetStringAsync($"{BaseUrl}/{safeMode}/traders");
        var tradersRuTask = Http.GetStringAsync($"{BaseUrl}/{safeMode}/traders_ru");
        var mapsTask = Http.GetStringAsync($"{BaseUrl}/{safeMode}/maps");
        var mapsRuTask = Http.GetStringAsync($"{BaseUrl}/{safeMode}/maps_ru");
        await Task.WhenAll(tradersTask, tradersRuTask, mapsTask, mapsRuTask);

        progress?.Invoke("Загружаю квесты, достижения и убежище (RU)...", 36);
        var tasksTask = Http.GetStringAsync($"{BaseUrl}/{safeMode}/tasks");
        var tasksRuTask = Http.GetStringAsync($"{BaseUrl}/{safeMode}/tasks_ru");
        var hideoutTask = Http.GetStringAsync($"{BaseUrl}/{safeMode}/hideout");
        var hideoutRuTask = Http.GetStringAsync($"{BaseUrl}/{safeMode}/hideout_ru");
        await Task.WhenAll(tasksTask, tasksRuTask, hideoutTask, hideoutRuTask);

        progress?.Invoke("Загружаю предметы, патроны и цены барахолки...", 60);
        var itemsTask = Http.GetStringAsync($"{BaseUrl}/{safeMode}/items");
        var itemsRuTask = Http.GetStringAsync($"{BaseUrl}/{safeMode}/items_ru");
        var itemsEnTask = TryGetStringAsync($"{BaseUrl}/{safeMode}/items_en");
        await Task.WhenAll((Task)itemsTask, itemsRuTask, itemsEnTask);

        progress?.Invoke("Загружаю бартеры, крафты и сезон...", 78);
        var bartersTask = TryGetStringAsync($"{BaseUrl}/{safeMode}/barters");
        var craftsTask = TryGetStringAsync($"{BaseUrl}/{safeMode}/crafts");
        var seasonTask = safeMode == "pvp-season" ? TryGetStringAsync($"{BaseUrl}/pvp-season/season") : Task.FromResult<string?>(null);
        var seasonRuTask = safeMode == "pvp-season" ? TryGetStringAsync($"{BaseUrl}/pvp-season/season_ru") : Task.FromResult<string?>(null);
        await Task.WhenAll((Task)bartersTask, craftsTask, seasonTask, seasonRuTask);

        progress?.Invoke($"Собираю локальный кэш v{SettingsService.AppVersion}...", 90);

        var tradersRu = ParseDict(tradersRuTask.Result);
        var mapsRu = ParseDict(mapsRuTask.Result);
        var tasksRu = ParseDict(tasksRuTask.Result);
        var itemsRu = ParseDict(itemsRuTask.Result);
        var itemsEn = itemsEnTask.Result != null ? ParseDict(itemsEnTask.Result) : new Dictionary<string, string>(StringComparer.Ordinal);
        var hideoutRu = ParseDict(hideoutRuTask.Result);
        var seasonRu = seasonRuTask.Result != null ? ParseDict(seasonRuTask.Result) : new Dictionary<string, string>(StringComparer.Ordinal);

        var tradersSlim = BuildTraders(tradersTask.Result, tradersRu);
        var (mapsSlim, lootTypesSlim, goonReports) = BuildMapsAndLootTypes(mapsTask.Result, mapsRu);
        var (tasksSlim, collectorItems, extrasSlim) = BuildTasksAndExtras(tasksTask.Result, tasksRu);
        var itemsSlim = BuildItems(itemsTask.Result, itemsRu, itemsEn);
        var ammoSlim = BuildAmmo(itemsTask.Result, itemsRu, itemsEn);
        var weaponsSlim = BuildWeapons(itemsTask.Result, itemsRu);
        var hideoutSlim = BuildHideout(hideoutTask.Result, hideoutRu);
        var bartersSlim = bartersTask.Result != null ? BuildBarters(bartersTask.Result) : new JsonArray();
        var craftsSlim = craftsTask.Result != null ? BuildCrafts(craftsTask.Result) : new JsonArray();
        var seasonSlim = (safeMode == "pvp-season" && seasonTask.Result != null)
            ? BuildSeason(seasonTask.Result, seasonRu)
            : new JsonObject();

        bool hasBarters = bartersSlim.Count > 0;
        bool hasCrafts = craftsSlim.Count > 0;
        bool hasAmmo = ammoSlim.Count > 0;
        bool hasSeason = safeMode == "pvp-season" && seasonSlim.Count > 0;

        var meta = new JsonObject
        {
            ["schemaVersion"] = CacheSchemaVersion,
            ["mode"] = safeMode,
            ["updatedAt"] = DateTime.UtcNow.ToString("o"),
            ["appVersion"] = SettingsService.AppVersion,
            ["mapsCount"] = mapsSlim.Count,
            ["tasksCount"] = tasksSlim.Count,
            ["itemsCount"] = itemsSlim.Count,
            ["tradersCount"] = tradersSlim.Count,
            ["ammoCount"] = ammoSlim.Count,
            ["bartersCount"] = bartersSlim.Count,
            ["craftsCount"] = craftsSlim.Count,
            ["hasBarters"] = hasBarters,
            ["hasCrafts"] = hasCrafts,
            ["hasAmmo"] = hasAmmo,
            ["hasSeason"] = hasSeason,
            ["goonReports"] = goonReports,
            ["collectorItems"] = collectorItems
        };

        await WriteAtomicAsync(Path.Combine(dir, "traders.json"), tradersSlim.ToJsonString(CompactOpts));
        await WriteAtomicAsync(Path.Combine(dir, "maps.json"), mapsSlim.ToJsonString(CompactOpts));
        await WriteAtomicAsync(Path.Combine(dir, "loot_types.json"), lootTypesSlim.ToJsonString(CompactOpts));
        await WriteAtomicAsync(Path.Combine(dir, "tasks.json"), tasksSlim.ToJsonString(CompactOpts));
        await WriteAtomicAsync(Path.Combine(dir, "items.json"), itemsSlim.ToJsonString(CompactOpts));
        await WriteAtomicAsync(Path.Combine(dir, "ammo.json"), ammoSlim.ToJsonString(CompactOpts));
        await WriteAtomicAsync(Path.Combine(dir, "weapons.json"), weaponsSlim.ToJsonString(CompactOpts));
        await WriteAtomicAsync(Path.Combine(dir, "hideout.json"), hideoutSlim.ToJsonString(CompactOpts));
        await WriteAtomicAsync(Path.Combine(dir, "barters.json"), bartersSlim.ToJsonString(CompactOpts));
        await WriteAtomicAsync(Path.Combine(dir, "crafts.json"), craftsSlim.ToJsonString(CompactOpts));
        await WriteAtomicAsync(Path.Combine(dir, "extras.json"), extrasSlim.ToJsonString(CompactOpts));
        await WriteAtomicAsync(Path.Combine(dir, "season.json"), seasonSlim.ToJsonString(CompactOpts));
        await WriteAtomicAsync(Path.Combine(dir, "meta.json"), meta.ToJsonString(CompactOpts));

        progress?.Invoke("Данные обновлены!", 100);
        return new
        {
            mode = safeMode,
            updatedAt = meta["updatedAt"]?.ToString(),
            appVersion = SettingsService.AppVersion,
            mapsCount = mapsSlim.Count,
            tasksCount = tasksSlim.Count,
            itemsCount = itemsSlim.Count,
            ammoCount = ammoSlim.Count,
            bartersCount = bartersSlim.Count,
            craftsCount = craftsSlim.Count,
            hasBarters,
            hasCrafts,
            hasAmmo,
            hasSeason
        };
    }

    private static Dictionary<string, string> ParseDict(string json)
    {
        var dict = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in data.EnumerateObject())
                {
                    if (p.Value.ValueKind == JsonValueKind.String)
                        dict[p.Name] = p.Value.GetString() ?? "";
                }
            }
        }
        catch { }
        return dict;
    }

    private static string Tr(Dictionary<string, string> dict, string? key, string fallback = "")
    {
        if (string.IsNullOrEmpty(key)) return fallback;
        return dict.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v : (string.IsNullOrEmpty(fallback) ? key : fallback);
    }

    private static JsonObject BuildTraders(string raw, Dictionary<string, string> ru)
    {
        var outObj = new JsonObject();
        using var doc = JsonDocument.Parse(raw);
        if (!doc.RootElement.TryGetProperty("data", out var data)) return outObj;
        foreach (var p in data.EnumerateObject())
        {
            var v = p.Value;
            if (v.ValueKind != JsonValueKind.Object) continue;
            var id = GetStr(v, "id", p.Name);
            var nameKey = GetStr(v, "name");
            var norm = GetStr(v, "normalizedName");

            var levels = new JsonArray();
            if (v.TryGetProperty("levels", out var lvArr) && lvArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var lv in lvArr.EnumerateArray())
                {
                    if (lv.ValueKind != JsonValueKind.Object) continue;
                    levels.Add(new JsonObject
                    {
                        ["level"] = GetInt(lv, "level"),
                        ["reqLvl"] = GetInt(lv, "requiredPlayerLevel"),
                        ["reqRep"] = Math.Round(GetDbl(lv, "requiredReputation"), 2),
                        ["reqCom"] = GetInt(lv, "requiredCommerce"),
                        ["payRate"] = Math.Round(GetDbl(lv, "payRate"), 3)
                    });
                }
            }

            outObj[id] = new JsonObject
            {
                ["id"] = id,
                ["name"] = Tr(ru, nameKey, norm),
                ["normalizedName"] = norm,
                ["currency"] = GetStr(v, "currency", "RUB"),
                ["resetTime"] = GetStr(v, "resetTime"),
                ["icon"] = $"https://assets.tarkov.dev/{id}.webp",
                ["levels"] = levels
            };
        }
        return outObj;
    }

    private static (JsonObject maps, JsonObject lootTypes, JsonArray goonReports) BuildMapsAndLootTypes(string raw, Dictionary<string, string> ru)
    {
        var outObj = new JsonObject();
        var lootTypes = new JsonObject();
        var goonReports = new JsonArray();
        var mapIdToNorm = new Dictionary<string, string>(StringComparer.Ordinal);
        using var doc = JsonDocument.Parse(raw);
        if (!doc.RootElement.TryGetProperty("data", out var data))
            return (outObj, lootTypes, goonReports);

        if (data.TryGetProperty("lootContainers", out var ltEl) && ltEl.ValueKind == JsonValueKind.Object)
        {
            foreach (var lp in ltEl.EnumerateObject())
            {
                var lv = lp.Value;
                var nKey = GetStr(lv, "name");
                var norm = GetStr(lv, "normalizedName");
                lootTypes[lp.Name] = new JsonObject
                {
                    ["norm"] = norm,
                    ["name"] = Tr(ru, nKey, norm)
                };
            }
        }

        if (!data.TryGetProperty("maps", out var mapsEl))
            return (outObj, lootTypes, goonReports);

        foreach (var p in mapsEl.EnumerateObject())
        {
            var m = p.Value;
            var id = GetStr(m, "id", p.Name);
            var norm = GetStr(m, "normalizedName");

            var extracts = new JsonArray();
            if (m.TryGetProperty("extracts", out var exArr) && exArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var ex in exArr.EnumerateArray())
                {
                    var exNameKey = GetStr(ex, "name");
                    extracts.Add(new JsonObject
                    {
                        ["id"] = GetStr(ex, "id"),
                        ["key"] = exNameKey,
                        ["name"] = Tr(ru, exNameKey, exNameKey),
                        ["faction"] = GetStr(ex, "faction"),
                        ["pos"] = PosArr(ex, "position"),
                        ["outline"] = OutlineArr(ex)
                    });
                }
            }

            var spawns = new JsonArray();
            if (m.TryGetProperty("spawns", out var spArr) && spArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var sp in spArr.EnumerateArray())
                {
                    var sides = new JsonArray();
                    if (sp.TryGetProperty("sides", out var sArr) && sArr.ValueKind == JsonValueKind.Array)
                        foreach (var s in sArr.EnumerateArray()) sides.Add(s.GetString());
                    var cats = new JsonArray();
                    if (sp.TryGetProperty("categories", out var cArr) && cArr.ValueKind == JsonValueKind.Array)
                        foreach (var c in cArr.EnumerateArray()) cats.Add(c.GetString());
                    spawns.Add(new JsonObject
                    {
                        ["pos"] = PosArr(sp, "position"),
                        ["sides"] = sides,
                        ["categories"] = cats
                    });
                }
            }

            var bosses = new JsonArray();
            if (m.TryGetProperty("bosses", out var bArr) && bArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var b in bArr.EnumerateArray())
                {
                    var locs = new JsonArray();
                    if (b.TryGetProperty("spawnLocations", out var slArr) && slArr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var sl in slArr.EnumerateArray())
                        {
                            var pts = new JsonArray();
                            if (sl.TryGetProperty("positions", out var posArr) && posArr.ValueKind == JsonValueKind.Array)
                            {
                                foreach (var pt in posArr.EnumerateArray())
                                    pts.Add(new JsonArray { GetDbl(pt, "x"), GetDbl(pt, "y"), GetDbl(pt, "z") });
                            }
                            var slName = GetStr(sl, "name");
                            locs.Add(new JsonObject
                            {
                                ["name"] = Tr(ru, slName, slName),
                                ["chance"] = GetDbl(sl, "chance"),
                                ["positions"] = pts
                            });
                        }
                    }
                    bosses.Add(new JsonObject
                    {
                        ["mob"] = GetStr(b, "mob"),
                        ["spawnChance"] = GetDbl(b, "spawnChance"),
                        ["locations"] = locs
                    });
                }
            }

            var locks = new JsonArray();
            if (m.TryGetProperty("locks", out var lArr) && lArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var lk in lArr.EnumerateArray())
                {
                    locks.Add(new JsonObject
                    {
                        ["key"] = GetStr(lk, "key"),
                        ["type"] = GetStr(lk, "lockType"),
                        ["power"] = lk.TryGetProperty("needsPower", out var np) && np.ValueKind == JsonValueKind.True,
                        ["pos"] = PosArr(lk, "position")
                    });
                }
            }

            var transits = new JsonArray();
            if (m.TryGetProperty("transits", out var tArr) && tArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var tr in tArr.EnumerateArray())
                {
                    var descKey = GetStr(tr, "description");
                    transits.Add(new JsonObject
                    {
                        ["name"] = Tr(ru, descKey, descKey),
                        ["to"] = GetStr(tr, "map"),
                        ["pos"] = PosArr(tr, "position")
                    });
                }
            }

            var switches = new JsonArray();
            if (m.TryGetProperty("switches", out var swArr) && swArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var sw in swArr.EnumerateArray())
                {
                    var swKey = GetStr(sw, "name");
                    switches.Add(new JsonObject
                    {
                        ["id"] = GetStr(sw, "id"),
                        ["name"] = Tr(ru, swKey, swKey),
                        ["pos"] = PosArr(sw, "position")
                    });
                }
            }

            var hazards = new JsonArray();
            if (m.TryGetProperty("hazards", out var hzArr) && hzArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var hz in hzArr.EnumerateArray())
                {
                    hazards.Add(new JsonObject
                    {
                        ["type"] = GetStr(hz, "hazardType"),
                        ["pos"] = PosArr(hz, "position"),
                        ["outline"] = OutlineArr(hz)
                    });
                }
            }

            var loot = new JsonArray();
            if (m.TryGetProperty("lootContainers", out var lcArr) && lcArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var lc in lcArr.EnumerateArray())
                {
                    var pos = PosArr(lc, "position");
                    if (pos == null) continue;
                    loot.Add(new JsonArray
                    {
                        pos[0]!.GetValue<double>(),
                        pos[1]!.GetValue<double>(),
                        pos[2]!.GetValue<double>(),
                        GetStr(lc, "lootContainer")
                    });
                }
            }

            var btrStops = new JsonArray();
            if (m.TryGetProperty("btrStops", out var btrArr) && btrArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var bs in btrArr.EnumerateArray())
                {
                    if (bs.ValueKind != JsonValueKind.Object) continue;
                    var bsKey = GetStr(bs, "name");
                    btrStops.Add(new JsonObject
                    {
                        ["name"] = Tr(ru, bsKey, bsKey),
                        ["x"] = Math.Round(GetDbl(bs, "x"), 2),
                        ["y"] = Math.Round(GetDbl(bs, "y"), 2),
                        ["z"] = Math.Round(GetDbl(bs, "z"), 2)
                    });
                }
            }

            var accessKeys = new JsonArray();
            if (m.TryGetProperty("accessKeys", out var akArr) && akArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var ak in akArr.EnumerateArray())
                    if (ak.ValueKind == JsonValueKind.String && ak.GetString() is string aks)
                        accessKeys.Add(aks);
            }

            mapIdToNorm[id] = norm;
            outObj[id] = new JsonObject
            {
                ["id"] = id,
                ["name"] = Tr(ru, GetStr(m, "name"), norm),
                ["normalizedName"] = norm,
                ["nameId"] = GetStr(m, "nameId"),
                ["description"] = Tr(ru, GetStr(m, "description"), ""),
                ["raidDuration"] = GetInt(m, "raidDuration"),
                ["players"] = GetStr(m, "players"),
                ["minPlayerLevel"] = GetInt(m, "minPlayerLevel"),
                ["maxPlayerLevel"] = GetInt(m, "maxPlayerLevel"),
                ["rot"] = GetDbl(m, "coordinateToCardinalRotation"),
                ["extracts"] = extracts,
                ["spawns"] = spawns,
                ["bosses"] = bosses,
                ["locks"] = locks,
                ["transits"] = transits,
                ["switches"] = switches,
                ["hazards"] = hazards,
                ["lootContainers"] = loot,
                ["btrStops"] = btrStops,
                ["accessKeys"] = accessKeys
            };
        }

        if (data.TryGetProperty("goonReports", out var grArr) && grArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var gr in grArr.EnumerateArray())
            {
                if (gr.ValueKind != JsonValueKind.Object) continue;
                var mapId = GetStr(gr, "map");
                var mapNorm = mapIdToNorm.TryGetValue(mapId, out var mn) ? mn : "";
                string tsStr = "";
                if (gr.TryGetProperty("timestamp", out var tsEl))
                {
                    tsStr = tsEl.ValueKind switch
                    {
                        JsonValueKind.String => tsEl.GetString() ?? "",
                        JsonValueKind.Number => tsEl.GetInt64().ToString(),
                        _ => ""
                    };
                }
                goonReports.Add(new JsonObject
                {
                    ["map"] = mapId,
                    ["mapNorm"] = mapNorm,
                    ["timestamp"] = tsStr
                });
            }
        }

        return (outObj, lootTypes, goonReports);
    }

    private static (JsonObject tasks, JsonArray collectorItems, JsonObject extras) BuildTasksAndExtras(string raw, Dictionary<string, string> ru)
    {
        var outObj = new JsonObject();
        var collectorItems = new JsonArray();
        var achievementsArr = new JsonArray();
        var prestigeArr = new JsonArray();
        var extras = new JsonObject
        {
            ["achievements"] = achievementsArr,
            ["prestige"] = prestigeArr
        };
        var reqGraph = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var directKappa = new HashSet<string>(StringComparer.Ordinal);

        using var doc = JsonDocument.Parse(raw);
        if (!doc.RootElement.TryGetProperty("data", out var data))
            return (outObj, collectorItems, extras);

        if (data.TryGetProperty("achievements", out var achEl))
        {
            IEnumerable<JsonElement> achItems = achEl.ValueKind == JsonValueKind.Object
                ? achEl.EnumerateObject().Select(x => x.Value)
                : (achEl.ValueKind == JsonValueKind.Array ? achEl.EnumerateArray().ToList() : Enumerable.Empty<JsonElement>());

            foreach (var a in achItems)
            {
                if (a.ValueKind != JsonValueKind.Object) continue;
                var aNameKey = GetStr(a, "name");
                var aDescKey = GetStr(a, "description");
                achievementsArr.Add(new JsonObject
                {
                    ["id"] = GetStr(a, "id"),
                    ["name"] = Tr(ru, aNameKey, GetStr(a, "normalizedName")),
                    ["desc"] = Tr(ru, aDescKey, ""),
                    ["side"] = GetStr(a, "normalizedSide", GetStr(a, "side")),
                    ["rarity"] = GetStr(a, "normalizedRarity", GetStr(a, "rarity")),
                    ["hidden"] = a.TryGetProperty("hidden", out var hd) && hd.ValueKind == JsonValueKind.True,
                    ["ic"] = GetStr(a, "imageLink")
                });
            }
        }

        if (data.TryGetProperty("prestige", out var presEl) && presEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var pr in presEl.EnumerateArray())
            {
                if (pr.ValueKind != JsonValueKind.Object) continue;
                var pNameKey = GetStr(pr, "name");
                prestigeArr.Add(new JsonObject
                {
                    ["id"] = GetStr(pr, "id"),
                    ["name"] = Tr(ru, pNameKey, $"Престиж {GetInt(pr, "prestigeLevel")}"),
                    ["lvl"] = GetInt(pr, "prestigeLevel"),
                    ["ic"] = GetStr(pr, "iconLink", GetStr(pr, "imageLink"))
                });
            }
        }

        if (!data.TryGetProperty("tasks", out var tasksEl))
            return (outObj, collectorItems, extras);

        foreach (var p in tasksEl.EnumerateObject())
        {
            var t = p.Value;
            var id = GetStr(t, "id", p.Name);

            var reqs = new List<string>();
            if (t.TryGetProperty("taskRequirements", out var rqArr) && rqArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var rq in rqArr.EnumerateArray())
                {
                    if (rq.ValueKind != JsonValueKind.Object) continue;
                    var tid = GetStr(rq, "task");
                    if (!string.IsNullOrEmpty(tid)) reqs.Add(tid);
                }
            }
            reqGraph[id] = reqs;

            if (t.TryGetProperty("kappaRequired", out var kr) && kr.ValueKind == JsonValueKind.True)
                directKappa.Add(id);

            if (id == CollectorTaskId && t.TryGetProperty("objectives", out var colObjs) && colObjs.ValueKind == JsonValueKind.Array)
            {
                foreach (var co in colObjs.EnumerateArray())
                {
                    if (co.TryGetProperty("items", out var cItems) && cItems.ValueKind == JsonValueKind.Array && cItems.GetArrayLength() > 0)
                    {
                        var itemId = cItems[0].GetString();
                        if (!string.IsNullOrEmpty(itemId)) collectorItems.Add(itemId);
                    }
                }
            }
        }

        // Compute transitive Kappa set from Collector + direct kappaRequired flags
        var kappaSet = new HashSet<string>(directKappa, StringComparer.Ordinal);
        var queue = new Queue<string>(directKappa);
        if (reqGraph.ContainsKey(CollectorTaskId)) { kappaSet.Add(CollectorTaskId); queue.Enqueue(CollectorTaskId); }
        while (queue.Count > 0)
        {
            var cur = queue.Dequeue();
            if (!reqGraph.TryGetValue(cur, out var deps)) continue;
            foreach (var d in deps)
            {
                if (kappaSet.Add(d)) queue.Enqueue(d);
            }
        }

        foreach (var p in tasksEl.EnumerateObject())
        {
            var t = p.Value;
            var id = GetStr(t, "id", p.Name);
            var mapId = GetStr(t, "map");

            var objs = new JsonArray();
            var mapIds = new HashSet<string>(StringComparer.Ordinal);
            if (!string.IsNullOrEmpty(mapId)) mapIds.Add(mapId);

            if (t.TryGetProperty("objectives", out var obArr) && obArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var ob in obArr.EnumerateArray())
                {
                    var zones = new JsonArray();
                    if (ob.TryGetProperty("zones", out var zArr) && zArr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var z in zArr.EnumerateArray())
                        {
                            var zMap = GetStr(z, "map");
                            if (!string.IsNullOrEmpty(zMap)) mapIds.Add(zMap);
                            zones.Add(new JsonObject
                            {
                                ["map"] = zMap,
                                ["pos"] = PosArr(z, "position"),
                                ["outline"] = OutlineArr(z)
                            });
                        }
                    }

                    var possible = new JsonArray();
                    if (ob.TryGetProperty("possibleLocations", out var plArr) && plArr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var pl in plArr.EnumerateArray())
                        {
                            var plMap = GetStr(pl, "map");
                            if (!string.IsNullOrEmpty(plMap)) mapIds.Add(plMap);
                            var pts = new JsonArray();
                            if (pl.TryGetProperty("positions", out var pArr) && pArr.ValueKind == JsonValueKind.Array)
                            {
                                foreach (var pt in pArr.EnumerateArray())
                                    pts.Add(new JsonArray { GetDbl(pt, "x"), GetDbl(pt, "y"), GetDbl(pt, "z") });
                            }
                            possible.Add(new JsonObject { ["map"] = plMap, ["positions"] = pts });
                        }
                    }

                    var reqKeys = new JsonArray();
                    if (ob.TryGetProperty("requiredKeys", out var rkArr) && rkArr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var group in rkArr.EnumerateArray())
                        {
                            if (group.ValueKind == JsonValueKind.Array)
                            {
                                var g = new JsonArray();
                                foreach (var k in group.EnumerateArray())
                                    if (k.ValueKind == JsonValueKind.String) g.Add(k.GetString());
                                if (g.Count > 0) reqKeys.Add(g);
                            }
                        }
                    }

                    var itemIds = new JsonArray();
                    if (ob.TryGetProperty("items", out var itArr) && itArr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var it in itArr.EnumerateArray())
                            if (it.ValueKind == JsonValueKind.String) itemIds.Add(it.GetString());
                    }

                    var obMaps = new JsonArray();
                    if (ob.TryGetProperty("maps", out var omArr) && omArr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var om in omArr.EnumerateArray())
                        {
                            if (om.ValueKind == JsonValueKind.String)
                            {
                                var mid = om.GetString()!;
                                obMaps.Add(mid);
                                mapIds.Add(mid);
                            }
                        }
                    }

                    var descKey = GetStr(ob, "description");
                    objs.Add(new JsonObject
                    {
                        ["id"] = GetStr(ob, "id"),
                        ["desc"] = Tr(ru, descKey, descKey),
                        ["type"] = GetStr(ob, "type"),
                        ["count"] = GetInt(ob, "count", 1),
                        ["optional"] = ob.TryGetProperty("optional", out var op) && op.ValueKind == JsonValueKind.True,
                        ["fir"] = ob.TryGetProperty("foundInRaid", out var fir) && fir.ValueKind == JsonValueKind.True,
                        ["maps"] = obMaps,
                        ["zones"] = zones,
                        ["possible"] = possible,
                        ["keys"] = reqKeys,
                        ["items"] = itemIds
                    });
                }
            }

            var reqJson = new JsonArray();
            if (reqGraph.TryGetValue(id, out var rqList))
                foreach (var r in rqList) reqJson.Add(r);

            var reqDetailsJson = new JsonArray();
            if (t.TryGetProperty("taskRequirements", out var rqDetArr) && rqDetArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var rq in rqDetArr.EnumerateArray())
                {
                    if (rq.ValueKind != JsonValueKind.Object) continue;
                    var tid = GetStr(rq, "task");
                    if (string.IsNullOrEmpty(tid)) continue;
                    var statusArr = new JsonArray();
                    if (rq.TryGetProperty("status", out var stEl))
                    {
                        if (stEl.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var s in stEl.EnumerateArray())
                                if (s.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(s.GetString()))
                                    statusArr.Add(s.GetString());
                        }
                        else if (stEl.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(stEl.GetString()))
                        {
                            statusArr.Add(stEl.GetString());
                        }
                    }
                    reqDetailsJson.Add(new JsonObject
                    {
                        ["task"] = tid,
                        ["status"] = statusArr
                    });
                }
            }

            var otherReqJson = new JsonArray();
            if (t.TryGetProperty("otherRequirements", out var orArr) && orArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var orEl in orArr.EnumerateArray())
                {
                    if (orEl.ValueKind != JsonValueKind.Object) continue;
                    var oType = GetStr(orEl, "type");
                    if (string.Equals(oType, "globalVariable", StringComparison.OrdinalIgnoreCase))
                    {
                        otherReqJson.Add(new JsonObject
                        {
                            ["type"] = "globalVariable",
                            ["varId"] = GetStr(orEl, "variableId"),
                            ["op"] = GetStr(orEl, "compareMethod"),
                            ["val"] = GetInt(orEl, "value")
                        });
                    }
                    else if (string.Equals(oType, "dialogue", StringComparison.OrdinalIgnoreCase))
                    {
                        var trIds = new JsonArray();
                        if (orEl.TryGetProperty("traders", out var dTrArr) && dTrArr.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var dt in dTrArr.EnumerateArray())
                                if (dt.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(dt.GetString()))
                                    trIds.Add(dt.GetString());
                        }
                        otherReqJson.Add(new JsonObject
                        {
                            ["type"] = "dialogue",
                            ["traders"] = trIds
                        });
                    }
                }
            }

            var mapsJson = new JsonArray();
            foreach (var mid in mapIds) mapsJson.Add(mid);

            var trReq = new JsonArray();
            if (t.TryGetProperty("traderRequirements", out var trArr) && trArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var tr in trArr.EnumerateArray())
                {
                    if (tr.ValueKind != JsonValueKind.Object) continue;
                    var rType = GetStr(tr, "requirementType", "level");
                    var op = GetStr(tr, "compareMethod", ">=");
                    var rawVal = tr.TryGetProperty("value", out var vEl) && vEl.ValueKind == JsonValueKind.Number
                        ? Math.Round(vEl.GetDouble(), 4)
                        : GetDbl(tr, "level");
                    var trObj = new JsonObject
                    {
                        ["trader"] = GetStr(tr, "trader"),
                        ["type"] = rType,
                        ["op"] = op,
                        ["val"] = rawVal
                    };
                    if (string.Equals(rType, "level", StringComparison.OrdinalIgnoreCase))
                        trObj["level"] = (int)Math.Round(rawVal);
                    trReq.Add(trObj);
                }
            }

            var nkArrOut = new JsonArray();
            if (t.TryGetProperty("neededKeys", out var nkArr) && nkArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var nk in nkArr.EnumerateArray())
                {
                    if (nk.ValueKind != JsonValueKind.Object) continue;
                    var keys = new JsonArray();
                    if (nk.TryGetProperty("keys", out var kArr) && kArr.ValueKind == JsonValueKind.Array)
                        foreach (var k in kArr.EnumerateArray())
                            if (k.ValueKind == JsonValueKind.String && k.GetString() is string ks) keys.Add(ks);
                    nkArrOut.Add(new JsonObject
                    {
                        ["map"] = GetStr(nk, "map"),
                        ["keys"] = keys
                    });
                }
            }

            var rewArr = new JsonArray();
            var repRewArr = new JsonArray();
            if (t.TryGetProperty("finishRewards", out var frEl) && frEl.ValueKind == JsonValueKind.Object)
            {
                if (frEl.TryGetProperty("items", out var fiArr) && fiArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var fi in fiArr.EnumerateArray())
                    {
                        if (fi.ValueKind != JsonValueKind.Object) continue;
                        var itemId = GetStr(fi, "item");
                        if (string.IsNullOrEmpty(itemId)) continue;
                        rewArr.Add(new JsonObject
                        {
                            ["id"] = itemId,
                            ["count"] = GetInt(fi, "count", 1)
                        });
                    }
                }
                if (frEl.TryGetProperty("traderStanding", out var tsArr) && tsArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var ts in tsArr.EnumerateArray())
                    {
                        if (ts.ValueKind != JsonValueKind.Object) continue;
                        var traderId = GetStr(ts, "trader");
                        if (string.IsNullOrEmpty(traderId)) continue;
                        repRewArr.Add(new JsonObject
                        {
                            ["trader"] = traderId,
                            ["amount"] = Math.Round(GetDbl(ts, "standing"), 3)
                        });
                    }
                }
            }

            var nameKey = GetStr(t, "name");
            outObj[id] = new JsonObject
            {
                ["id"] = id,
                ["name"] = Tr(ru, nameKey, nameKey),
                ["trader"] = GetStr(t, "trader"),
                ["map"] = mapId,
                ["maps"] = mapsJson,
                ["minLvl"] = GetInt(t, "minPlayerLevel", 1),
                ["xp"] = GetInt(t, "experience"),
                ["kappa"] = kappaSet.Contains(id),
                ["lk"] = t.TryGetProperty("lightkeeperRequired", out var lkr) && lkr.ValueKind == JsonValueKind.True,
                ["faction"] = GetStr(t, "factionName", "Any"),
                ["wiki"] = GetStr(t, "wikiLink"),
                ["reqs"] = reqJson,
                ["reqDetails"] = reqDetailsJson,
                ["otherReq"] = otherReqJson,
                ["trReq"] = trReq,
                ["nk"] = nkArrOut,
                ["rew"] = rewArr,
                ["repRew"] = repRewArr,
                ["objs"] = objs
            };
        }

        return (outObj, collectorItems, extras);
    }

    private static bool HasType(JsonElement it, string typeName)
    {
        if (!it.TryGetProperty("types", out var tArr) || tArr.ValueKind != JsonValueKind.Array)
            return false;
        foreach (var t in tArr.EnumerateArray())
            if (t.ValueKind == JsonValueKind.String && string.Equals(t.GetString(), typeName, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    private static JsonObject BuildItems(string raw, Dictionary<string, string> ru, Dictionary<string, string> en)
    {
        var outObj = new JsonObject();
        using var doc = JsonDocument.Parse(raw);
        if (!doc.RootElement.TryGetProperty("data", out var data) ||
            !data.TryGetProperty("items", out var itemsEl))
            return outObj;

        foreach (var p in itemsEl.EnumerateObject())
        {
            var it = p.Value;
            var id = GetStr(it, "id", p.Name);

            int bestTraderPrice = 0;
            string bestTraderId = "";
            if (it.TryGetProperty("sellToTrader", out var stArr) && stArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var st in stArr.EnumerateArray())
                {
                    var pr = GetInt(st, "priceRUB");
                    if (pr > bestTraderPrice)
                    {
                        bestTraderPrice = pr;
                        bestTraderId = GetStr(st, "trader");
                    }
                }
            }

            var nameKey = GetStr(it, "name");
            var shortKey = GetStr(it, "shortName");
            outObj[id] = new JsonObject
            {
                ["n"] = Tr(ru, nameKey, GetStr(it, "normalizedName")),
                ["s"] = Tr(ru, shortKey, ""),
                ["en"] = Tr(en, nameKey, ""),
                ["p"] = GetInt(it, "lastLowPrice"),
                ["p24"] = GetInt(it, "avg24hPrice"),
                ["lo"] = GetInt(it, "low24hPrice"),
                ["hi"] = GetInt(it, "high24hPrice"),
                ["bp0"] = GetInt(it, "basePrice"),
                ["nf"] = HasType(it, "noFlea"),
                ["oc"] = GetInt(it, "lastOfferCount"),
                ["ch"] = Math.Round(GetDbl(it, "changeLast48hPercent"), 1),
                ["t"] = bestTraderPrice,
                ["ti"] = bestTraderId,
                ["ic"] = GetStr(it, "iconLink"),
                ["bg"] = GetStr(it, "backgroundColor", "default"),
                ["w"] = GetInt(it, "width", 1),
                ["h"] = GetInt(it, "height", 1),
                ["wt"] = Math.Round(GetDbl(it, "weight"), 2),
                ["wk"] = GetStr(it, "wikiLink")
            };
        }

        return outObj;
    }

    private static JsonArray BuildAmmo(string raw, Dictionary<string, string> ru, Dictionary<string, string> en)
    {
        var arr = new JsonArray();
        using var doc = JsonDocument.Parse(raw);
        if (!doc.RootElement.TryGetProperty("data", out var data) ||
            !data.TryGetProperty("items", out var itemsEl))
            return arr;

        foreach (var p in itemsEl.EnumerateObject())
        {
            var it = p.Value;
            if (!it.TryGetProperty("properties", out var props) || props.ValueKind != JsonValueKind.Object)
                continue;
            if (GetStr(props, "propertiesType") != "ItemPropertiesAmmo")
                continue;

            var id = GetStr(it, "id", p.Name);
            var nameKey = GetStr(it, "name");
            var shortKey = GetStr(it, "shortName");

            int buyPrice = 0;
            string buyTrader = "";
            int buyTraderLvl = 0;
            if (it.TryGetProperty("buyFromTrader", out var bfArr) && bfArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var bf in bfArr.EnumerateArray())
                {
                    if (bf.ValueKind != JsonValueKind.Object) continue;
                    var pr = GetInt(bf, "priceRUB");
                    if (pr > 0 && (buyPrice == 0 || pr < buyPrice))
                    {
                        buyPrice = pr;
                        buyTrader = GetStr(bf, "trader");
                        buyTraderLvl = GetInt(bf, "minTraderLevel");
                    }
                }
            }

            var price = GetInt(it, "lastLowPrice");
            if (price == 0) price = GetInt(it, "avg24hPrice");

            arr.Add(new JsonObject
            {
                ["id"] = id,
                ["n"] = Tr(ru, nameKey, GetStr(it, "normalizedName")),
                ["sn"] = Tr(ru, shortKey, ""),
                ["en"] = Tr(en, nameKey, ""),
                ["cal"] = GetStr(props, "caliber").Replace("Caliber", ""),
                ["dmg"] = GetInt(props, "damage"),
                ["pen"] = GetInt(props, "penetrationPower"),
                ["armDmg"] = GetInt(props, "armorDamage"),
                ["frag"] = Math.Round(GetDbl(props, "fragmentationChance"), 3),
                ["ric"] = Math.Round(GetDbl(props, "ricochetChance"), 3),
                ["penCh"] = Math.Round(GetDbl(props, "penetrationChance"), 3),
                ["spd"] = GetInt(props, "initialSpeed"),
                ["hb"] = Math.Round(GetDbl(props, "heavyBleedModifier"), 3),
                ["lb"] = Math.Round(GetDbl(props, "lightBleedModifier"), 3),
                ["trc"] = props.TryGetProperty("tracer", out var trcEl) && trcEl.ValueKind == JsonValueKind.True,
                ["acc"] = Math.Round(GetDbl(props, "accuracyModifier"), 3),
                ["rec"] = Math.Round(GetDbl(props, "recoilModifier"), 3),
                ["burn"] = Math.Round(GetDbl(props, "durabilityBurnFactor"), 3),
                ["heat"] = Math.Round(GetDbl(props, "heatFactor"), 3),
                ["mis"] = Math.Round(GetDbl(props, "misfireChance"), 3),
                ["fail"] = Math.Round(GetDbl(props, "failureToFeedChance"), 3),
                ["stk"] = GetInt(props, "stackMaxSize", GetInt(it, "stackMaxSize")),
                ["p"] = price,
                ["bp"] = buyPrice,
                ["tr"] = buyTrader,
                ["trLvl"] = buyTraderLvl,
                ["nf"] = HasType(it, "noFlea"),
                ["ic"] = GetStr(it, "iconLink")
            });
        }

        return arr;
    }

    private static JsonArray BuildBarters(string raw)
    {
        var arr = new JsonArray();
        try
        {
            using var doc = JsonDocument.Parse(raw);
            if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
                return arr;

            foreach (var b in data.EnumerateArray())
            {
                if (b.ValueKind != JsonValueKind.Object) continue;
                var reqs = new JsonArray();
                if (b.TryGetProperty("requiredItems", out var rArr) && rArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var r in rArr.EnumerateArray())
                    {
                        if (r.ValueKind != JsonValueKind.Object) continue;
                        var rid = GetStr(r, "item");
                        if (string.IsNullOrEmpty(rid)) continue;
                        reqs.Add(new JsonObject { ["id"] = rid, ["c"] = GetInt(r, "count", 1) });
                    }
                }

                JsonObject? off = null;
                if (b.TryGetProperty("offeredItem", out var offEl) && offEl.ValueKind == JsonValueKind.Object)
                {
                    var oid = GetStr(offEl, "item");
                    if (!string.IsNullOrEmpty(oid))
                        off = new JsonObject { ["id"] = oid, ["c"] = GetInt(offEl, "count", 1) };
                }
                if (off == null) continue;

                arr.Add(new JsonObject
                {
                    ["id"] = GetStr(b, "id"),
                    ["tr"] = GetStr(b, "trader"),
                    ["lvl"] = GetInt(b, "minTraderLevel", 1),
                    ["task"] = GetStr(b, "taskUnlock"),
                    ["lim"] = GetInt(b, "buyLimit"),
                    ["req"] = reqs,
                    ["off"] = off
                });
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"BuildBarters failed: {ex.Message}");
        }
        return arr;
    }

    private static JsonArray BuildCrafts(string raw)
    {
        var arr = new JsonArray();
        try
        {
            using var doc = JsonDocument.Parse(raw);
            if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
                return arr;

            foreach (var c in data.EnumerateArray())
            {
                if (c.ValueKind != JsonValueKind.Object) continue;
                var reqs = new JsonArray();
                if (c.TryGetProperty("requiredItems", out var rArr) && rArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var r in rArr.EnumerateArray())
                    {
                        if (r.ValueKind != JsonValueKind.Object) continue;
                        var rid = GetStr(r, "item");
                        if (string.IsNullOrEmpty(rid)) continue;
                        reqs.Add(new JsonObject { ["id"] = rid, ["c"] = GetInt(r, "count", 1) });
                    }
                }

                JsonObject? prod = null;
                if (c.TryGetProperty("productItem", out var prodEl) && prodEl.ValueKind == JsonValueKind.Object)
                {
                    var pid = GetStr(prodEl, "item");
                    if (!string.IsNullOrEmpty(pid))
                        prod = new JsonObject { ["id"] = pid, ["c"] = GetInt(prodEl, "count", 1) };
                }
                if (prod == null) continue;

                arr.Add(new JsonObject
                {
                    ["id"] = GetStr(c, "id"),
                    ["st"] = GetStr(c, "station"),
                    ["lvl"] = GetInt(c, "level", 1),
                    ["dur"] = GetInt(c, "duration"),
                    ["task"] = GetStr(c, "taskUnlock"),
                    ["req"] = reqs,
                    ["prod"] = prod
                });
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"BuildCrafts failed: {ex.Message}");
        }
        return arr;
    }

    private static JsonObject BuildSeason(string raw, Dictionary<string, string> ru)
    {
        var outObj = new JsonObject();
        try
        {
            using var doc = JsonDocument.Parse(raw);
            if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
                return outObj;

            var perksOut = new JsonObject();
            if (data.TryGetProperty("perks", out var perksEl) && perksEl.ValueKind == JsonValueKind.Object)
            {
                foreach (var group in new[] { "common", "personal" })
                {
                    var gArr = new JsonArray();
                    if (perksEl.TryGetProperty(group, out var srcArr) && srcArr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var pk in srcArr.EnumerateArray())
                        {
                            if (pk.ValueKind != JsonValueKind.Object) continue;
                            var excl = new JsonArray();
                            if (pk.TryGetProperty("exclusiveToPerks", out var exEl) && exEl.ValueKind == JsonValueKind.Array)
                            {
                                foreach (var ex in exEl.EnumerateArray())
                                    if (ex.ValueKind == JsonValueKind.String && ex.GetString() is string exs) excl.Add(exs);
                            }
                            var pNameKey = GetStr(pk, "name");
                            var pDescKey = GetStr(pk, "description");
                            gArr.Add(new JsonObject
                            {
                                ["id"] = GetStr(pk, "id"),
                                ["name"] = Tr(ru, pNameKey, pNameKey),
                                ["desc"] = Tr(ru, pDescKey, ""),
                                ["points"] = pk.TryGetProperty("points", out var ptEl) && ptEl.ValueKind == JsonValueKind.Number ? ptEl.GetInt32() : 0,
                                ["excl"] = excl,
                                ["ic"] = GetStr(pk, "imageLink")
                            });
                        }
                    }
                    perksOut[group] = gArr;
                }
            }

            long start = data.TryGetProperty("start", out var stEl) && stEl.ValueKind == JsonValueKind.Number ? stEl.GetInt64() : 0;
            long end = data.TryGetProperty("end", out var enEl) && enEl.ValueKind == JsonValueKind.Number ? enEl.GetInt64() : 0;
            var sNameKey = GetStr(data, "name");
            outObj["id"] = GetStr(data, "id");
            outObj["name"] = Tr(ru, sNameKey, sNameKey);
            outObj["start"] = start;
            outObj["end"] = end;
            outObj["imageLink"] = GetStr(data, "imageLink");
            outObj["perks"] = perksOut;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"BuildSeason failed: {ex.Message}");
        }
        return outObj;
    }

    private static JsonObject BuildWeapons(string raw, Dictionary<string, string> ru)
    {
        var weapons = new JsonObject();
        var mods = new JsonObject();
        using var doc = JsonDocument.Parse(raw);
        if (!doc.RootElement.TryGetProperty("data", out var data) ||
            !data.TryGetProperty("items", out var itemsEl))
            return new JsonObject { ["weapons"] = weapons, ["mods"] = mods };

        foreach (var p in itemsEl.EnumerateObject())
        {
            var it = p.Value;
            if (!it.TryGetProperty("properties", out var props) || props.ValueKind != JsonValueKind.Object)
                continue;
            var pType = GetStr(props, "propertiesType");
            var id = GetStr(it, "id", p.Name);

            bool isWeapon = pType == "ItemPropertiesWeapon";
            bool isMod = pType is "ItemPropertiesWeaponMod" or "ItemPropertiesBarrel" or "ItemPropertiesMagazine" or "ItemPropertiesScope";
            if (!isWeapon && !isMod) continue;

            // Best trader buy offer
            int buyPrice = 0;
            string buyTrader = "";
            if (it.TryGetProperty("buyFromTrader", out var bfArr) && bfArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var bf in bfArr.EnumerateArray())
                {
                    var pr = GetInt(bf, "priceRUB");
                    if (pr > 0 && (buyPrice == 0 || pr < buyPrice))
                    {
                        buyPrice = pr;
                        buyTrader = GetStr(bf, "trader");
                    }
                }
            }

            var slotsArr = new JsonArray();
            if (props.TryGetProperty("slots", out var sArr) && sArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var sl in sArr.EnumerateArray())
                {
                    var allowItems = new JsonArray();
                    var allowCats = new JsonArray();
                    var exclItems = new JsonArray();
                    var exclCats = new JsonArray();
                    if (sl.TryGetProperty("filters", out var fl) && fl.ValueKind == JsonValueKind.Object)
                    {
                        if (fl.TryGetProperty("allowedItems", out var ai) && ai.ValueKind == JsonValueKind.Array)
                            foreach (var x in ai.EnumerateArray()) if (x.GetString() is string sx) allowItems.Add(sx);
                        if (fl.TryGetProperty("allowedCategories", out var ac) && ac.ValueKind == JsonValueKind.Array)
                            foreach (var x in ac.EnumerateArray()) if (x.GetString() is string sx) allowCats.Add(sx);
                        if (fl.TryGetProperty("excludedItems", out var ei) && ei.ValueKind == JsonValueKind.Array)
                            foreach (var x in ei.EnumerateArray()) if (x.GetString() is string sx) exclItems.Add(sx);
                        if (fl.TryGetProperty("excludedCategories", out var ec) && ec.ValueKind == JsonValueKind.Array)
                            foreach (var x in ec.EnumerateArray()) if (x.GetString() is string sx) exclCats.Add(sx);
                    }
                    slotsArr.Add(new JsonObject
                    {
                        ["id"] = GetStr(sl, "nameId", GetStr(sl, "id")),
                        ["name"] = GetStr(sl, "nameId", GetStr(sl, "name")),
                        ["req"] = sl.TryGetProperty("required", out var rq) && rq.ValueKind == JsonValueKind.True,
                        ["ai"] = allowItems,
                        ["ac"] = allowCats,
                        ["ei"] = exclItems,
                        ["ec"] = exclCats
                    });
                }
            }

            var cats = new JsonArray();
            if (it.TryGetProperty("categories", out var cArr) && cArr.ValueKind == JsonValueKind.Array)
                foreach (var c in cArr.EnumerateArray()) if (c.GetString() is string cs) cats.Add(cs);

            var nameKey = GetStr(it, "name");
            var shortKey = GetStr(it, "shortName");
            var price = GetInt(it, "lastLowPrice");
            if (price == 0) price = GetInt(it, "avg24hPrice");

            if (isWeapon)
            {
                var defParts = new JsonArray();
                if (it.TryGetProperty("containsItems", out var ciArr) && ciArr.ValueKind == JsonValueKind.Array)
                    foreach (var ci in ciArr.EnumerateArray())
                        if (ci.TryGetProperty("item", out var cii) && cii.GetString() is string sid) defParts.Add(sid);

                weapons[id] = new JsonObject
                {
                    ["id"] = id,
                    ["n"] = Tr(ru, nameKey, GetStr(it, "normalizedName")),
                    ["s"] = Tr(ru, shortKey, ""),
                    ["ic"] = GetStr(it, "iconLink"),
                    ["cal"] = GetStr(props, "caliber").Replace("Caliber", ""),
                    ["ergo"] = GetDbl(props, "ergonomics"),
                    ["rv"] = GetDbl(props, "recoilVertical"),
                    ["rh"] = GetDbl(props, "recoilHorizontal"),
                    ["rpm"] = GetInt(props, "fireRate"),
                    ["eff"] = GetInt(props, "effectiveDistance"),
                    ["wt"] = Math.Round(GetDbl(it, "weight"), 3),
                    ["p"] = price,
                    ["bp"] = buyPrice,
                    ["bt"] = buyTrader,
                    ["def"] = defParts,
                    ["slots"] = slotsArr
                };
            }
            else
            {
                var recMod = GetDbl(it, "recoilModifier");
                if (recMod == 0)
                {
                    var propRec = GetDbl(props, "recoilModifier");
                    if (propRec != 0) recMod = Math.Round(propRec * 100.0, 2);
                }
                mods[id] = new JsonObject
                {
                    ["id"] = id,
                    ["n"] = Tr(ru, nameKey, GetStr(it, "normalizedName")),
                    ["s"] = Tr(ru, shortKey, ""),
                    ["ic"] = GetStr(it, "iconLink"),
                    ["cats"] = cats,
                    ["ergo"] = GetDbl(it, "ergonomicsModifier", GetDbl(props, "ergonomics")),
                    ["rec"] = Math.Round(recMod, 2),
                    ["acc"] = Math.Round(GetDbl(it, "accuracyModifier"), 2),
                    ["vel"] = Math.Round(GetDbl(it, "velocity"), 2),
                    ["wt"] = Math.Round(GetDbl(it, "weight"), 3),
                    ["p"] = price,
                    ["bp"] = buyPrice,
                    ["bt"] = buyTrader,
                    ["cap"] = GetInt(props, "capacity"),
                    ["slots"] = slotsArr
                };
            }
        }

        return new JsonObject { ["weapons"] = weapons, ["mods"] = mods };
    }

    private static JsonArray BuildHideout(string raw, Dictionary<string, string> ru)
    {
        var arr = new JsonArray();
        using var doc = JsonDocument.Parse(raw);
        if (!doc.RootElement.TryGetProperty("data", out var data)) return arr;

        JsonElement stationsEl = data;
        if (data.TryGetProperty("hideoutStations", out var hs)) stationsEl = hs;
        else if (data.TryGetProperty("stations", out var st)) stationsEl = st;

        foreach (var entry in stationsEl.ValueKind == JsonValueKind.Object
                     ? stationsEl.EnumerateObject().Select(x => x.Value)
                     : stationsEl.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object) continue;
            var id = GetStr(entry, "id");
            var levels = new JsonArray();
            if (entry.TryGetProperty("levels", out var lvArr) && lvArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var lv in lvArr.EnumerateArray())
                {
                    var items = new JsonArray();
                    if (lv.TryGetProperty("itemRequirements", out var irArr) && irArr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var ir in irArr.EnumerateArray())
                        {
                            var fir = false;
                            if (ir.TryGetProperty("attributes", out var attr) && attr.ValueKind == JsonValueKind.Object &&
                                attr.TryGetProperty("foundInRaid", out var firEl) && firEl.ValueKind == JsonValueKind.True)
                                fir = true;
                            items.Add(new JsonObject
                            {
                                ["item"] = GetStr(ir, "item"),
                                ["count"] = GetInt(ir, "count", 1),
                                ["fir"] = fir
                            });
                        }
                    }
                    var bonuses = new JsonArray();
                    if (lv.TryGetProperty("bonuses", out var bnArr) && bnArr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var bn in bnArr.EnumerateArray())
                        {
                            if (bn.ValueKind != JsonValueKind.Object) continue;
                            var bNameKey = GetStr(bn, "name");
                            bonuses.Add(new JsonObject
                            {
                                ["type"] = GetStr(bn, "type"),
                                ["name"] = Tr(ru, bNameKey, bNameKey),
                                ["value"] = Math.Round(GetDbl(bn, "value"), 3)
                            });
                        }
                    }

                    var trReq = new JsonArray();
                    if (lv.TryGetProperty("traderRequirements", out var trArr) && trArr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var tr in trArr.EnumerateArray())
                        {
                            if (tr.ValueKind != JsonValueKind.Object) continue;
                            trReq.Add(new JsonObject
                            {
                                ["trader"] = GetStr(tr, "trader"),
                                ["level"] = GetInt(tr, "value", GetInt(tr, "level"))
                            });
                        }
                    }

                    var stReq = new JsonArray();
                    if (lv.TryGetProperty("stationLevelRequirements", out var srArr) && srArr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var sr in srArr.EnumerateArray())
                        {
                            if (sr.ValueKind != JsonValueKind.Object) continue;
                            stReq.Add(new JsonObject
                            {
                                ["station"] = GetStr(sr, "station"),
                                ["level"] = GetInt(sr, "level")
                            });
                        }
                    }

                    levels.Add(new JsonObject
                    {
                        ["level"] = GetInt(lv, "level"),
                        ["time"] = GetInt(lv, "constructionTime"),
                        ["bonuses"] = bonuses,
                        ["trReq"] = trReq,
                        ["stReq"] = stReq,
                        ["items"] = items
                    });
                }
            }
            var nKey = GetStr(entry, "name");
            arr.Add(new JsonObject
            {
                ["id"] = id,
                ["name"] = Tr(ru, nKey, GetStr(entry, "normalizedName")),
                ["icon"] = GetStr(entry, "imageLink"),
                ["levels"] = levels
            });
        }
        return arr;
    }

    private static JsonArray? PosArr(JsonElement el, string prop)
    {
        if (!el.TryGetProperty(prop, out var p) || p.ValueKind != JsonValueKind.Object) return null;
        return new JsonArray { Math.Round(GetDbl(p, "x"), 2), Math.Round(GetDbl(p, "y"), 2), Math.Round(GetDbl(p, "z"), 2) };
    }

    private static JsonArray? OutlineArr(JsonElement el)
    {
        if (!el.TryGetProperty("outline", out var arr) || arr.ValueKind != JsonValueKind.Array || arr.GetArrayLength() == 0)
            return null;
        var outArr = new JsonArray();
        foreach (var pt in arr.EnumerateArray())
            outArr.Add(new JsonArray { Math.Round(GetDbl(pt, "x"), 2), Math.Round(GetDbl(pt, "z"), 2) });
        return outArr;
    }

    private static string GetStr(JsonElement el, string prop, string fallback = "")
    {
        if (!el.TryGetProperty(prop, out var v)) return fallback;
        return v.ValueKind == JsonValueKind.String ? (v.GetString() ?? fallback) : fallback;
    }

    private static int GetInt(JsonElement el, string prop, int fallback = 0)
    {
        if (!el.TryGetProperty(prop, out var v)) return fallback;
        return v.ValueKind == JsonValueKind.Number ? (int)Math.Round(v.GetDouble()) : fallback;
    }

    private static double GetDbl(JsonElement el, string prop, double fallback = 0)
    {
        if (!el.TryGetProperty(prop, out var v)) return fallback;
        return v.ValueKind == JsonValueKind.Number ? v.GetDouble() : fallback;
    }
}
