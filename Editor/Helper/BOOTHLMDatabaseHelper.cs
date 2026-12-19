// Copyright (c) 2025-2026 sakurayuki
#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using SQLite4Unity3d;
using UnityEditor;
using UnityEditorAssetBrowser.Models;
using UnityEngine;

namespace UnityEditorAssetBrowser.Helper
{
    /// <summary>
    /// BOOTHLMのSQLiteデータベース（data.db）の読み込みを支援するヘルパークラス
    /// SQLite4Unity3dを使用してデータベースにアクセスします
    /// </summary>
    public static class BOOTHLMDatabaseHelper
    {
        // クエリ結果を受け取るための内部クラス
        private class BoothItemResult
        {
            public int id { get; set; }
            public string? registered_id { get; set; }
            public string? name { get; set; }
            public string? shop_name { get; set; }
            public string? thumbnail_url { get; set; }
            public string? description { get; set; }
            public string? category_name { get; set; }
            public string? created_at { get; set; }
            public string? updated_at { get; set; }
            public bool adult { get; set; }
        }
        // user_item_infoテーブル用クエリ結果クラス
        private class UserItemResult
        {
            public int id { get; set; }
            public string name { get; set; } = "";
            public string shop_name { get; set; } = "";
            public string? thumbnail_filename { get; set; }
            public string? category_name { get; set; }
            public string? description { get; set; }
            public bool adult { get; set; }
            public string created_at { get; set; } = "";
            public string updated_at { get; set; } = "";
        }

        private class TagResult
        {
            public int booth_item_id { get; set; }
            public string? tag { get; set; }
        }

        private class ListResult
        {
            public int id { get; set; }
            public string? title { get; set; }
            public string? description { get; set; }
        }

        private class SmartListCriteriaResult
        {
            public string? text { get; set; }
            public int? category_id { get; set; }
            public int? subcategory_id { get; set; }
            public string? age_restriction { get; set; }
        }

        private class PreferenceBlobResult
        {
            public byte[]? value { get; set; }
        }

        // キャッシュ
        private static readonly Dictionary<(int id, BOOTHLMListType type, int limit), List<string>> _registeredIdsCache = new Dictionary<(int, BOOTHLMListType, int), List<string>>();
        private static readonly Dictionary<(int id, BOOTHLMListType type), int> _countCache = new Dictionary<(int, BOOTHLMListType), int>();

        private static bool _nativeSqliteLoadAttempted;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibraryW(string lpFileName);

        /// <summary>
        /// SQLite接続を開く。接続前にネイティブsqlite3.dllのロードを保証する
        /// </summary>
        private static SQLiteConnection OpenReadOnly(string dbPath)
        {
            EnsureNativeSqliteLoaded();
            return new SQLiteConnection(dbPath, SQLiteOpenFlags.ReadOnly);
        }

        /// <summary>
        /// パッケージ同梱のネイティブsqlite3.dllをフルパスで明示的にロードする。
        /// Unityのプラグイン解決だけに任せると、配置やPluginImporter設定の
        /// 影響でDllImport("sqlite3")が解決できない場合があるため。
        /// 一度ロードされれば、以降のDllImportは同名モジュールとして解決される。
        /// </summary>
        private static void EnsureNativeSqliteLoaded()
        {
            if (_nativeSqliteLoadAttempted) return;
            _nativeSqliteLoadAttempted = true;

            // 同梱DLLはWindows x64用。BOOTHLM自体もWindowsアプリのため他OSでは何もしない
            if (Application.platform != RuntimePlatform.WindowsEditor) return;

            var candidates = new List<string>();

            var packageInfo = UnityEditor.PackageManager.PackageInfo.FindForAssembly(
                typeof(BOOTHLMDatabaseHelper).Assembly);
            if (!string.IsNullOrEmpty(packageInfo?.resolvedPath))
            {
                candidates.Add(Path.Combine(
                    packageInfo.resolvedPath, "Editor", "Plugins", "x64", "sqlite3.dll"));
            }

            // GUIDはEditor/Plugins/x64/sqlite3.dll.metaのもの（パッケージ外配置時の保険）
            string assetPath = AssetDatabase.GUIDToAssetPath("fa0bd10668c962844a62b81bb587f325");
            if (!string.IsNullOrEmpty(assetPath))
            {
                candidates.Add(Path.GetFullPath(assetPath));
            }

            foreach (string candidate in candidates)
            {
                if (!File.Exists(candidate)) continue;

                IntPtr handle = LoadLibraryW(candidate);
                if (handle != IntPtr.Zero)
                {
                    DebugLogger.Log($"Loaded native sqlite3.dll from: {candidate}");
                    return;
                }

                Debug.LogWarning(
                    $"[UniAsset] Failed to load native sqlite3.dll from {candidate}: " +
                    $"Win32 error {Marshal.GetLastWin32Error()}");
                return;
            }

            Debug.LogWarning(
                "[UniAsset] Native sqlite3.dll was not found in the package. " +
                "BOOTHLM database loading will fail.");
        }

        /// <summary>
        /// キャッシュをクリアする
        /// </summary>
        public static void ClearCache()
        {
            _registeredIdsCache.Clear();
            _countCache.Clear();
        }

        /// <summary>
        /// BOOTHLMのデータベースファイルを読み込む
        /// </summary>
        /// <param name="dbPath">data.dbへのフルパス</param>
        /// <returns>読み込んだデータベース。失敗時はnull</returns>
        public static BOOTHLMDatabase? LoadBOOTHLMDatabase(string dbPath)
        {
            // DB再読み込み時はキャッシュもクリア
            ClearCache();

            DebugLogger.Log($"Starting to load BOOTHLM database from: {dbPath}");

            if (!File.Exists(dbPath))
            {
                DebugLogger.LogWarning($"BOOTHLM database file not found at: {dbPath}");
                return null;
            }

            var items = new List<BOOTHLMItem>();
            var lists = new List<BOOTHLMList>();

            try
            {
                // SQLiteConnectionを作成（SQLite4Unity3d）
                using (var connection = OpenReadOnly(dbPath))
                {
                    DebugLogger.Log("SQLite DB connected.");

                    // リスト情報の取得。テーブル構成はBOOTHLMのバージョンで
                    // 変わり得るため、片方の取得に失敗しても全体を
                    // 読み込み失敗にせず、取れた分だけ使う
                    try
                    {
                        var normalLists = connection.Query<ListResult>("SELECT id, title, description FROM lists");
                        lists.AddRange(normalLists.Select(l => new BOOTHLMList { Id = l.id, Title = l.title ?? "", Description = l.description ?? "", Type = BOOTHLMListType.Normal }));
                    }
                    catch (Exception ex)
                    {
                        Debug.LogWarning($"[UniAsset] Failed to load BOOTHLM lists: {ex.Message}");
                    }

                    try
                    {
                        var smartLists = connection.Query<ListResult>("SELECT id, title, description FROM smart_lists");
                        lists.AddRange(smartLists.Select(l => new BOOTHLMList { Id = l.id, Title = l.title ?? "", Description = l.description ?? "", Type = BOOTHLMListType.Smart }));
                    }
                    catch (Exception ex)
                    {
                        Debug.LogWarning($"[UniAsset] Failed to load BOOTHLM smart lists: {ex.Message}");
                    }

                    // アイテム情報の取得クエリ
                    string query = @"
                        SELECT
                            b.id,
                            r.id as registered_id,
                            b.name,
                            s.name as shop_name,
                            b.thumbnail_url,
                            b.description,
                            c.name as category_name,
                            r.created_at,
                            r.updated_at,
                            b.adult
                        FROM booth_items b
                        INNER JOIN registered_items r ON b.id = r.booth_item_id
                        LEFT JOIN shops s ON b.shop_subdomain = s.subdomain
                        LEFT JOIN sub_categories c ON b.sub_category = c.id";

                    var results = connection.Query<BoothItemResult>(query);

                    // タグを一括取得してDictionaryに変換（失敗しても
                    // アイテム自体の読み込みは続ける）
                    var tagsLookup = new Dictionary<int, List<string>>();
                    try
                    {
                        var allTags = connection.Query<TagResult>("SELECT booth_item_id, tag FROM booth_item_tag_relations");
                        tagsLookup = allTags
                            .Where(t => !string.IsNullOrEmpty(t.tag))
                            .GroupBy(t => t.booth_item_id)
                            .ToDictionary(g => g.Key, g => g.Select(t => t.tag!).ToList());
                    }
                    catch (Exception ex)
                    {
                        Debug.LogWarning($"[UniAsset] Failed to load BOOTHLM tags: {ex.Message}");
                    }

                    foreach (var result in results)
                    {
                        items.Add(MapResultToItem(result, tagsLookup));
                    }

                    // user_item_infoテーブルのデータも取得（失敗しても
                    // 通常アイテムの読み込み結果は活かす）
                    try
                    {
                        var userItemResults = connection.Query<UserItemResult>(@"
                            SELECT u.*, c.name as category_name
                            FROM user_item_info u
                            LEFT JOIN sub_categories c ON u.sub_category = c.id");
                        foreach (var userItem in userItemResults)
                        {
                            items.Add(MapUserItemResultToItem(userItem));
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.LogWarning($"[UniAsset] Failed to load BOOTHLM user items: {ex.Message}");
                    }
                }

                DebugLogger.Log($"Loaded {items.Count} items and {lists.Count} lists from BOOTHLM database.");
                return new BOOTHLMDatabase(items, lists);
            }
            catch (Exception ex)
            {
                // 読み込み失敗はリストタブが出ない等の目に見える不具合に
                // 直結するため、デバッグモードでなくても理由が分かるよう
                // 常に警告を出す（読み込み1回につき1件だけ）
                Debug.LogWarning(
                    $"[UniAsset] Failed to load BOOTHLM database from {dbPath}: {ex.Message}" +
                    (ex.InnerException != null ? $" (inner: {ex.InnerException.Message})" : ""));
                DebugLogger.LogError($"Failed to load BOOTHLM database: {ex.Message}\n{ex.StackTrace}");
                return null;
            }
        }

        /// <summary>
        /// preferencesテーブルのitem_directory_pathからデータ保存先パスを取得する
        /// </summary>
        /// <param name="dbPath">data.dbへのフルパス</param>
        /// <returns>パス。取得できない場合はnull</returns>
        public static string? GetItemDirectoryPathFromPreferences(string dbPath)
        {
            try
            {
                if (!File.Exists(dbPath)) return null;

                using (var connection = OpenReadOnly(dbPath))
                {
                    // まずBLOB（カラム型BLOB想定）で取得を試す
                    var blob = connection.Query<PreferenceBlobResult>("SELECT item_directory_path AS value FROM preferences LIMIT 1").FirstOrDefault();
                    var path = DecodePath(blob?.value);

                    // 別形式（key/valueスタイルのBLOB）も試す
                    if (string.IsNullOrEmpty(path))
                    {
                        blob = connection.Query<PreferenceBlobResult>("SELECT value FROM preferences WHERE key = 'item_directory_path' LIMIT 1").FirstOrDefault();
                        path = DecodePath(blob?.value);
                    }

                    if (!string.IsNullOrEmpty(path))
                    {
                        DebugLogger.Log($"Detected BOOTHLM data path from preferences: {path}");
                        return path;
                    }
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError($"Failed to read item_directory_path from preferences: {ex.Message}");
            }

            return null;
        }

        private class RegisteredIdResult
        {
            public string? registered_id { get; set; }
        }

        private class ListItemResult
        {
            public string? item_id { get; set; }
        }

        /// <summary>
        /// 指定されたリストのアイテムIDリストを取得する
        /// </summary>
        public static List<string> GetListItemRegisteredIds(BOOTHLMList list, int limit = -1)
        {
            // キャッシュチェック
            var cacheKey = (list.Id, list.Type, limit);
            if (_registeredIdsCache.TryGetValue(cacheKey, out var cachedIds))
            {
                return cachedIds;
            }

            string appDataPath = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string dbPath = Path.Combine(appDataPath, "pm.booth.library-manager", "data.db");

            if (!File.Exists(dbPath))
            {
                DebugLogger.LogError($"DB file not found: {dbPath}");
                return new List<string>();
            }

            var ids = new List<string>();

            try
            {
                using (var connection = OpenReadOnly(dbPath))
                {
                    if (list.Type == BOOTHLMListType.Normal)
                    {
                        string query = "SELECT item_id FROM list_items WHERE list_id = ?";
                        if (limit > 0) query += $" LIMIT {limit}";

                        var results = connection.Query<ListItemResult>(query, list.Id);
                        ids.AddRange(results.Select(r => r.item_id ?? "").Where(id => !string.IsNullOrEmpty(id)));
                    }
                    else // Smart List
                    {
                         string baseQuery = @"
                        SELECT
                            r.id as registered_id
                        FROM booth_items b
                        INNER JOIN registered_items r ON b.id = r.booth_item_id
                        LEFT JOIN sub_categories c ON b.sub_category = c.id";

                        // Criteriaの取得
                        var criteria = connection.Query<SmartListCriteriaResult>("SELECT * FROM smart_list_criteria WHERE smart_list_id = ?", list.Id).FirstOrDefault();
                        // Tagsの取得
                        var tags = connection.Query<TagResult>("SELECT tag FROM smart_list_tags WHERE smart_list_id = ?", list.Id).Select(t => t.tag).ToList();

                        string whereClause = " WHERE 1=1";
                        var args = new List<object>();

                        if (criteria != null)
                        {
                            if (!string.IsNullOrEmpty(criteria.text))
                            {
                                // テキスト検索: 商品名 OR 説明 OR URL(サブドメイン) OR ショップ名
                                whereClause += @" AND (
                                    b.name LIKE ? OR
                                    b.description LIKE ? OR
                                    b.shop_subdomain LIKE ? OR
                                    EXISTS (SELECT 1 FROM shops s WHERE s.subdomain = b.shop_subdomain AND s.name LIKE ?)
                                )";
                                string likeText = $"%{criteria.text}%";
                                args.Add(likeText);
                                args.Add(likeText);
                                args.Add(likeText);
                                args.Add(likeText);
                            }
                            if (criteria.category_id.HasValue)
                            {
                                whereClause += " AND b.sub_category IN (SELECT id FROM sub_categories WHERE parent_category_id = ?)";
                                args.Add(criteria.category_id.Value);
                            }
                            if (criteria.subcategory_id.HasValue)
                            {
                                whereClause += " AND b.sub_category = ?";
                                args.Add(criteria.subcategory_id.Value);
                            }
                            if (!string.IsNullOrEmpty(criteria.age_restriction))
                            {
                                if (criteria.age_restriction == "adult_only") whereClause += " AND b.adult = 1";
                                else if (criteria.age_restriction == "safe") whereClause += " AND b.adult = 0";
                            }
                        }

                        if (tags != null && tags.Count > 0)
                        {
                            // タグ条件: 指定されたすべてのタグを含む (AND条件)
                            // 各タグごとにEXISTS句を追加してANDでつなぐ
                            foreach (var tag in tags)
                            {
                                if (tag != null)
                                {
                                    whereClause += " AND EXISTS (SELECT 1 FROM booth_item_tag_relations tr WHERE tr.booth_item_id = b.id AND tr.tag = ?)";
                                    args.Add(tag);
                                }
                            }
                        }

                        string finalQuery = baseQuery + whereClause;
                        if (limit > 0) finalQuery += $" LIMIT {limit}";

                        var results = connection.Query<RegisteredIdResult>(finalQuery, args.ToArray());
                        ids.AddRange(results.Select(r => r.registered_id ?? "").Where(id => !string.IsNullOrEmpty(id)));
                    }
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError($"Failed to load list item ids: {ex.Message}");
            }

            // キャッシュに保存
            _registeredIdsCache[cacheKey] = ids;

            DebugLogger.Log($"Loaded {ids.Count} item ids for list {list.Title}");
            return ids;
        }

        /// <summary>
        /// リスト内のアイテム数を取得します
        /// </summary>
        public static int GetListItemCount(BOOTHLMList list)
        {
            // キャッシュチェック
            var cacheKey = (list.Id, list.Type);
            if (_countCache.TryGetValue(cacheKey, out var cachedCount))
            {
                return cachedCount;
            }

            try
            {
                string appDataPath = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                string dbPath = Path.Combine(appDataPath, "pm.booth.library-manager", "data.db");

                if (!File.Exists(dbPath)) return 0;

                using (var connection = OpenReadOnly(dbPath))
                {
                    int count = 0;
                    if (list.Type == BOOTHLMListType.Normal)
                    {
                        count = connection.ExecuteScalar<int>("SELECT COUNT(*) FROM list_items WHERE list_id = ?", list.Id);
                    }
                    else // Smart List
                    {
                        string baseQuery = @"
                        SELECT COUNT(*)
                        FROM booth_items b
                        INNER JOIN registered_items r ON b.id = r.booth_item_id
                        LEFT JOIN sub_categories c ON b.sub_category = c.id";

                        // Criteriaの取得
                        var criteria = connection.Query<SmartListCriteriaResult>("SELECT * FROM smart_list_criteria WHERE smart_list_id = ?", list.Id).FirstOrDefault();
                        // Tagsの取得
                        var tags = connection.Query<TagResult>("SELECT tag FROM smart_list_tags WHERE smart_list_id = ?", list.Id).Select(t => t.tag).ToList();

                        string whereClause = " WHERE 1=1";
                        var args = new List<object>();

                        if (criteria != null)
                        {
                            if (!string.IsNullOrEmpty(criteria.text))
                            {
                                whereClause += @" AND (
                                    b.name LIKE ? OR
                                    b.description LIKE ? OR
                                    b.shop_subdomain LIKE ? OR
                                    EXISTS (SELECT 1 FROM shops s WHERE s.subdomain = b.shop_subdomain AND s.name LIKE ?)
                                )";
                                string likeText = $"%{criteria.text}%";
                                args.Add(likeText);
                                args.Add(likeText);
                                args.Add(likeText);
                                args.Add(likeText);
                            }
                            if (criteria.category_id.HasValue)
                            {
                                whereClause += " AND b.sub_category IN (SELECT id FROM sub_categories WHERE parent_category_id = ?)";
                                args.Add(criteria.category_id.Value);
                            }
                            if (criteria.subcategory_id.HasValue)
                            {
                                whereClause += " AND b.sub_category = ?";
                                args.Add(criteria.subcategory_id.Value);
                            }
                            if (!string.IsNullOrEmpty(criteria.age_restriction))
                            {
                                if (criteria.age_restriction == "adult_only") whereClause += " AND b.adult = 1";
                                else if (criteria.age_restriction == "safe") whereClause += " AND b.adult = 0";
                            }
                        }

                        if (tags != null && tags.Count > 0)
                        {
                            foreach (var tag in tags)
                            {
                                if (tag != null)
                                {
                                    whereClause += " AND EXISTS (SELECT 1 FROM booth_item_tag_relations tr WHERE tr.booth_item_id = b.id AND tr.tag = ?)";
                                    args.Add(tag);
                                }
                            }
                        }

                        string finalQuery = baseQuery + whereClause;
                        count = connection.ExecuteScalar<int>(finalQuery, args.ToArray());
                    }

                    // キャッシュに保存
                    _countCache[cacheKey] = count;
                    return count;
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError($"Failed to count list items: {ex.Message}");
                return 0;
            }
        }

        private static BOOTHLMItem MapResultToItem(BoothItemResult result, Dictionary<int, List<string>> tagsLookup)
        {
            // booth_items/registered_items由来はb+7桁ゼロ埋め
            string regId = "";
            if (!string.IsNullOrEmpty(result.registered_id) && int.TryParse(result.registered_id, out int regNum))
                regId = $"b{regNum:D7}";
            else
                regId = result.registered_id ?? "";

            return new BOOTHLMItem
            {
                Id = result.id,
                RegisteredId = regId,
                Name = result.name ?? "",
                ShopName = result.shop_name ?? "",
                ThumbnailUrl = result.thumbnail_url,
                Description = result.description,
                CategoryName = result.category_name ?? "不明",
                CreatedAt = ParseDateTime(result.created_at),
                UpdatedAt = ParseDateTime(result.updated_at),
                IsAdult = result.adult,
                Tags = tagsLookup.TryGetValue(result.id, out var tags) ? tags : new List<string>()
            };
        }

        // user_item_info → BOOTHLMItem変換
        private static BOOTHLMItem MapUserItemResultToItem(UserItemResult result)
        {
            return new BOOTHLMItem
            {
                Id = result.id,
                // RegisteredIdは "u" + 7桁ゼロ埋め
                RegisteredId = $"u{result.id:D7}",
                Name = result.name ?? "",
                ShopName = result.shop_name ?? "",
                ThumbnailUrl = result.thumbnail_filename, // ファイル名をURLとして扱う場合は要調整
                Description = result.description,
                CategoryName = result.category_name ?? "手動追加",
                CreatedAt = ParseDateTime(result.created_at),
                UpdatedAt = ParseDateTime(result.updated_at),
                IsAdult = result.adult,
                Tags = new List<string>() // 手動追加はタグなし
            };
        }

        /// <summary>
        /// SQLiteのISO8601形式文字列をDateTimeに変換
        /// </summary>
        private static DateTime ParseDateTime(string? dateStr)
        {
            if (string.IsNullOrEmpty(dateStr)) return DateTime.MinValue;
            if (DateTime.TryParse(dateStr, out DateTime result))
                return result;
            return DateTime.MinValue;
        }

        private static string? DecodePath(byte[]? data)
        {
            if (data == null || data.Length == 0) return null;

            // UTF-16LE（Windows BLOB想定）を最優先で解釈する
            if (data.Length % 2 == 0)
            {
                var unicode = Encoding.Unicode.GetString(data).Trim('\0');
                if (IsLikelyPath(unicode)) return NormalizePath(unicode);
            }

            return null;
        }

        private static bool IsLikelyPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            // ルート付きかつパス記号を含む場合に限定して採用
            return Path.IsPathRooted(path) || path.Contains(Path.DirectorySeparatorChar) || path.Contains(Path.AltDirectorySeparatorChar);
        }

        private static string NormalizePath(string path)
        {
            try
            {
                return Path.GetFullPath(path.Trim());
            }
            catch
            {
                return path.Trim();
            }
        }
    }
}
