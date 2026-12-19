// Copyright (c) 2025-2026 sakurayuki

#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditorAssetBrowser.Helper;
using UnityEditorAssetBrowser.Interfaces;
using UnityEditorAssetBrowser.Services;
using UnityEditorAssetBrowser.Windows;
using UnityEngine;

namespace UnityEditorAssetBrowser.Views
{
    /// <summary>
    /// アセットアイテムの表示を管理するビュー
    /// AvatarExplorerとKonoAssetのアイテムを統一的に表示する
    /// </summary>
    public class AssetItemView
    {
        private static readonly Regex CompactParentPattern = new Regex(
            @"^[a-z]\d+$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private readonly Dictionary<string, string> _packageLabelCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>パス存在判定のキャッシュ（毎OnGUIのstat回避用）</summary>
        private readonly Dictionary<string, bool> _pathExistsCache = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// パス存在判定のキャッシュを破棄する
        /// DB更新・ページ切替・表示アイテム変更時に呼ばれる
        /// </summary>
        public void InvalidatePathExistsCache()
        {
            _pathExistsCache.Clear();
        }

        private bool PathExistsCached(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            // true のみキャッシュする。false を固定すると一時的な stat 失敗や
            // 後からファイルが置かれた場合に、無効化まで表示が戻らなくなる
            if (_pathExistsCache.ContainsKey(path)) return true;
            bool exists = Directory.Exists(path) || File.Exists(path);
            if (exists) _pathExistsCache[path] = true;
            return exists;
        }

        private string? FirstExistingPath(string[]? itemPaths)
        {
            foreach (string path in itemPaths ?? Array.Empty<string>())
            {
                if (PathExistsCached(path)) return path;
            }
            return null;
        }

        /// <summary>メモのフォールドアウト状態</summary>
        private readonly Dictionary<string, bool> _memoFoldouts = new();

        /// <summary>UnityPackageのフォールドアウト状態</summary>
        private readonly Dictionary<string, bool> _unityPackageFoldouts = new();

        /// <summary>フォールドアウト開閉の世代（表示状態の変更検知用）</summary>
        public int FoldoutVersion { get; private set; }

        /// <summary>開いているメモフォールドアウトのキー一覧（表示状態の保存用）</summary>
        public List<string> CaptureOpenMemoFoldouts()
            => _memoFoldouts.Where(pair => pair.Value).Select(pair => pair.Key).ToList();

        /// <summary>開いているUnityPackageフォールドアウトのキー一覧（表示状態の保存用）</summary>
        public List<string> CaptureOpenPackageFoldouts()
            => _unityPackageFoldouts.Where(pair => pair.Value).Select(pair => pair.Key).ToList();

        /// <summary>保存されていたフォールドアウトの開閉状態を復元する</summary>
        public void RestoreOpenFoldouts(List<string>? openMemoFoldouts, List<string>? openPackageFoldouts)
        {
            _memoFoldouts.Clear();
            if (openMemoFoldouts != null)
            {
                foreach (string key in openMemoFoldouts)
                {
                    if (!string.IsNullOrEmpty(key)) _memoFoldouts[key] = true;
                }
            }

            _unityPackageFoldouts.Clear();
            if (openPackageFoldouts != null)
            {
                foreach (string key in openPackageFoldouts)
                {
                    if (!string.IsNullOrEmpty(key)) _unityPackageFoldouts[key] = true;
                }
            }
        }

        // 色を循環させる（赤、青、緑、黄、紫、水色）
        private static readonly Color[] LineColors = new Color[]
        {
            new Color(1f, 0f, 0f, 0.5f), // 赤
            new Color(0f, 0f, 1f, 0.5f), // 青
            new Color(0f, 1f, 0f, 0.5f), // 緑
            new Color(1f, 1f, 0f, 0.5f), // 黄
            new Color(1f, 0f, 1f, 0.5f), // 紫
            new Color(0f, 1f, 1f, 0.5f), // 水色
        };

        /// <summary>
        /// 一覧カードの描画（サムネ＋アセット名＋作者名のみ）
        /// </summary>
        /// <param name="item">表示するアイテム</param>
        /// <param name="cardWidth">カード幅（1アイテムあたりのサイズ）</param>
        /// <param name="selected">選択中かどうか</param>
        /// <param name="cardHeightOverride">カード高さの指定（0以下なら標準計算。
        /// 行数を増やすために少し詰める場合に使う）</param>
        /// <returns>クリックされたら true</returns>
        public bool DrawItemCard(IDatabaseItem item, float cardWidth, bool selected, float cardHeightOverride = 0f)
        {
            float padding = 6f;
            float titleHeight = EditorGUIUtility.singleLineHeight * 2f;
            float authorHeight = EditorGUIUtility.singleLineHeight;
            float cardHeight = cardHeightOverride > 0f
                ? cardHeightOverride
                : padding + (cardWidth - padding * 2f) + 4f + titleHeight + authorHeight + padding;

            Rect cardRect = GUILayoutUtility.GetRect(cardWidth, cardHeight, GUILayout.Width(cardWidth), GUILayout.Height(cardHeight));

            if (Event.current.type == EventType.Repaint)
            {
                Color background = selected
                    ? new Color(0.23f, 0.43f, 0.65f, 0.55f)
                    : new Color(0.5f, 0.5f, 0.5f, 0.12f);
                EditorGUI.DrawRect(cardRect, background);
                GUI.Box(cardRect, GUIContent.none, GUIStyleManager.BoxStyle);
            }

            // サムネ高さはカード高さから逆算（詰めた場合は少し低くなる。
            // ScaleToFit なので縦横比は保たれる）
            float thumbHeight = Mathf.Max(0f,
                cardHeight - padding * 2f - 4f - titleHeight - authorHeight);
            Rect thumbRect = new Rect(
                cardRect.x + padding,
                cardRect.y + padding,
                cardWidth - padding * 2f,
                thumbHeight);
            Texture2D? texture = GetItemTexture(item);
            if (texture != null && Event.current.type == EventType.Repaint)
            {
                GUI.DrawTexture(thumbRect, texture, ScaleMode.ScaleToFit);
            }

            Rect titleRect = new Rect(
                cardRect.x + padding,
                thumbRect.yMax + 4f,
                cardWidth - padding * 2f,
                titleHeight);
            GUI.Label(titleRect, item.GetTitle(), GUIStyleManager.WordWrappedLabel);

            Rect authorRect = new Rect(
                cardRect.x + padding,
                titleRect.yMax,
                cardWidth - padding * 2f,
                authorHeight);
            GUI.Label(authorRect, item.GetAuthor(), GUIStyleManager.Label);

            bool clicked = false;
            if (Event.current.type == EventType.MouseDown
                && Event.current.button == 0
                && cardRect.Contains(Event.current.mousePosition))
            {
                clicked = true;
                Event.current.Use();
            }

            // サムネD&Dでインポートリストへ追加する既存操作
            if (texture != null
                && Event.current.type == EventType.MouseDrag
                && thumbRect.Contains(Event.current.mousePosition))
            {
                DragAndDrop.PrepareStartDrag();
                DragAndDrop.SetGenericData("ImportQueue_DatabaseItem", item);
                DragAndDrop.objectReferences = new UnityEngine.Object[0];
                DragAndDrop.StartDrag(item.GetTitle());
                Event.current.Use();
            }

            return clicked;
        }

        /// <summary>
        /// 詳細カラムの描画（大きいサムネ＋基本情報＋ボタン＋分類セクション）
        /// </summary>
        /// <param name="item">表示するアイテム</param>
        /// <param name="contentWidth">詳細カラムの描画幅</param>
        public void ShowItemDetail(IDatabaseItem item, float contentWidth)
        {
            float imageSize = Mathf.Clamp(contentWidth - 20f, 120f, 320f);
            // サムネイルは右カラム内で中央寄せ（D&D判定もこの位置の矩形で行われる）
            EditorGUILayout.BeginHorizontal();
            GUILayout.FlexibleSpace();
            DrawItemImage(item, imageSize);
            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();

            DrawItemBasicInfo(item.GetTitle(), item.GetAuthor());
            DrawItemMetadata(item);
            DrawItemActionButtons(item.GetItemPaths(), item.GetBoothId(), item.GetImagePath());

            DrawUnityPackageSection(item.GetItemPaths(), item.GetTitle(), item.GetImagePath(), item.GetCategory(), item);
        }

        /// <summary>
        /// アイテムの基本情報（タイトル・作者）を描画
        /// </summary>
        private void DrawItemBasicInfo(string title, string author)
        {
            GUILayout.Label(title, GUIStyleManager.BoldWordWrappedLabel);
            GUILayout.Label($"{LocalizationService.Instance.GetString("author")}{author}", GUIStyleManager.Label);
        }

        /// <summary>
        /// アイテムのメタデータ（カテゴリ・対応アバター・タグ・メモ）を描画
        /// </summary>
        private void DrawItemMetadata(IDatabaseItem item)
        {
            // カテゴリ
            var category = item.GetCategory();
            if (!string.IsNullOrEmpty(category))
                DrawCategory(category);

            // 対応アバター
            DrawSupportedAvatars(item);

            // タグ
            var tags = item.GetTags();
            if (tags.Length > 0)
                GUILayout.Label($"{LocalizationService.Instance.GetString("tags")}{string.Join(", ", tags)}", GUIStyleManager.WordWrappedLabel);

            // メモ
            var memo = item.GetMemo();
            if (!string.IsNullOrEmpty(memo))
                DrawMemo(item.GetTitle(), memo);
        }

        /// <summary>
        /// アイテム操作ボタンを2列グリッドで描画
        /// （全幅縦積みだと詳細が縦に長くなりすぎるため）
        /// </summary>
        private void DrawItemActionButtons(string[] itemPaths, int boothItemId, string imagePath)
        {
            EditorGUILayout.Space(5);
            string? existingPath = FirstExistingPath(itemPaths);

            var actions = new List<KeyValuePair<string, Action>>
            {
                new KeyValuePair<string, Action>(
                    LocalizationService.Instance.GetString("set_folder_thumbnail"),
                    () => SetFolderThumbnail(imagePath)),
            };
            if (!string.IsNullOrEmpty(existingPath))
            {
                string path = existingPath;
                actions.Add(new KeyValuePair<string, Action>(
                    LocalizationService.Instance.GetString("open_explorer"),
                    () => OpenInExplorer(path)));
            }
            if (boothItemId > 0)
            {
                actions.Add(new KeyValuePair<string, Action>(
                    LocalizationService.Instance.GetString("open_product_page"),
                    () => Application.OpenURL($"https://booth.pm/ja/items/{boothItemId}")));
            }
            actions.Add(new KeyValuePair<string, Action>(
                LocalizationService.Instance.GetString("open_import_list"),
                () => ImportQueueWindow.ShowWindow()));

            for (int i = 0; i < actions.Count; i += 2)
            {
                EditorGUILayout.BeginHorizontal();
                for (int column = 0; column < 2; column++)
                {
                    int index = i + column;
                    if (index < actions.Count)
                    {
                        if (GUILayout.Button(actions[index].Key, GUIStyleManager.Button, GUILayout.ExpandWidth(true)))
                        {
                            actions[index].Value();
                        }
                    }
                    else
                    {
                        // 奇数個の最終行でも左ボタンを半幅に保つ
                        GUILayout.Label(GUIContent.none, GUILayout.ExpandWidth(true));
                    }
                }
                EditorGUILayout.EndHorizontal();
            }

            if (existingPath == null)
            {
                EditorGUILayout.HelpBox(LocalizationService.Instance.GetString("download_data_missing"), MessageType.Info);
            }
        }

        private static void OpenInExplorer(string path)
        {
            DebugLogger.Log($"Opening explorer for path: {path}");
            AssetFileServices.OpenInExplorer(path);
        }

        /// <summary>
        /// "フォルダにサムネイルを付与"の実行
        /// </summary>
        private static void SetFolderThumbnail(string imagePath)
        {
            DebugLogger.Log("SetFolderThumbnail button clicked");
            string folderPath = EditorUtility.OpenFolderPanel(
                LocalizationService.Instance.GetString("select_directory"),
                "Assets",
                ""
            );

            if (!string.IsNullOrEmpty(folderPath))
            {
                DebugLogger.Log($"Selected folder for thumbnail: {folderPath}");
                // Assetsフォルダからの相対パスに変換
                if (folderPath.StartsWith(Application.dataPath))
                {
                    folderPath = "Assets" + folderPath.Substring(Application.dataPath.Length);
                }

                UnityPackageServices.SetFolderThumbnails(new List<string> { folderPath }, imagePath, true);
            }
        }

        /// <summary>
        /// カテゴリの描画
        /// </summary>
        /// <param name="title">タイトル</param>
        /// <param name="category">カテゴリ</param>
        private void DrawCategory(string category)
        {
            GUILayout.Label($"{LocalizationService.Instance.GetString("category")}{category}", GUIStyleManager.Label);
        }

        /// <summary>
        /// 対応アバターの描画
        /// </summary>
        private void DrawSupportedAvatars(IDatabaseItem item)
        {
            if (item is IAvatarSupport { SupportsAllAvatars: true })
            {
                GUILayout.Label(LocalizationService.Instance.GetString("supports_all_avatars"), GUIStyleManager.WordWrappedLabel);
                return;
            }

            var supportedAvatars = item.GetSupportedAvatars();
            if (supportedAvatars.Length == 0) return;

            string supportedAvatarsText = $"{LocalizationService.Instance.GetString("supported_avatars")}{string.Join(", ", supportedAvatars)}";

            GUILayout.Label(supportedAvatarsText, GUIStyleManager.WordWrappedLabel);
        }

        /// <summary>
        /// メモの描画
        /// </summary>
        /// <param name="title">タイトル</param>
        /// <param name="memo">メモ</param>
        private void DrawMemo(string title, string memo)
        {
            string memoKey = $"{title}_memo";
            if (!_memoFoldouts.ContainsKey(memoKey))
            {
                _memoFoldouts[memoKey] = false;
            }

            var startRect = EditorGUILayout.GetControlRect(false, 0);
            var startY = startRect.y;
            var boxRect = EditorGUILayout.GetControlRect(false, EditorGUIUtility.singleLineHeight);

            if (Event.current.type == EventType.MouseDown && boxRect.Contains(Event.current.mousePosition))
            {
                _memoFoldouts[memoKey] = !_memoFoldouts[memoKey];
                FoldoutVersion++;
                GUI.changed = true;
                Event.current.Use();
            }

            string toggleText = _memoFoldouts[memoKey] ? $"▼{LocalizationService.Instance.GetString("memo")}" : $"▶{LocalizationService.Instance.GetString("memo")}";
            EditorGUI.LabelField(boxRect, toggleText, GUIStyleManager.Label);

            if (_memoFoldouts[memoKey])
            {
                EditorGUI.indentLevel++;
                EditorGUILayout.LabelField(memo ?? string.Empty, GUIStyleManager.WordWrappedLabel);
                EditorGUI.indentLevel--;
            }

            var endRect = GUILayoutUtility.GetLastRect();
            var endY = endRect.y + endRect.height;
            var frameRect = new Rect(
                startRect.x,
                startY,
                startRect.width,
                endY - startY + 10
            );
            EditorGUI.DrawRect(frameRect, new Color(0.5f, 0.5f, 0.5f, 0.2f));
            GUI.Box(frameRect, "", GUIStyleManager.BoxStyle);
        }

        /// <summary>
        /// アイテムのサムネイルテクスチャを取得する（無ければ null）
        /// </summary>
        private Texture2D? GetItemTexture(IDatabaseItem item)
        {
            string imagePath = item.GetImagePath();
            if (string.IsNullOrEmpty(imagePath)) return null;

            // URLまたはローカルファイルパスのチェック
            bool isUrl = imagePath.StartsWith("http://") || imagePath.StartsWith("https://");
            if (!isUrl && !PathExistsCached(imagePath)) return null;

            return ImageServices.Instance.LoadTexture(imagePath);
        }

        /// <summary>
        /// アイテム画像の描画
        /// </summary>
        /// <param name="item">表示するアイテム</param>
        /// <param name="size">描画サイズ</param>
        private void DrawItemImage(IDatabaseItem item, float size)
        {
            Texture2D? texture = GetItemTexture(item);

            Rect imageRect = GUILayoutUtility.GetRect(size, size, GUILayout.Width(size), GUILayout.Height(size));

            if (texture == null)
            {
                // 画像が無くても枠分のレイアウトを確保し、崩れを防ぐ
                if (Event.current.type == EventType.Repaint)
                {
                    GUI.Box(imageRect, GUIContent.none, GUIStyleManager.BoxStyle);
                }
                return;
            }

            if (Event.current.type == EventType.Repaint)
            {
                GUI.DrawTexture(imageRect, texture, ScaleMode.ScaleToFit);
            }

            // ドラッグ開始処理
            if (Event.current.type == EventType.MouseDrag && imageRect.Contains(Event.current.mousePosition))
            {
                DragAndDrop.PrepareStartDrag();
                DragAndDrop.SetGenericData("ImportQueue_DatabaseItem", item);
                DragAndDrop.objectReferences = new UnityEngine.Object[0];
                DragAndDrop.StartDrag(item.GetTitle());
                Event.current.Use();
            }
        }

        /// <summary>ファイル行の主操作ボタン幅のキャッシュ（ラベル文字列がキー）</summary>
        private readonly Dictionary<string, float> _fileRowButtonWidths = new Dictionary<string, float>();

        private float FileRowButtonWidth(string label)
        {
            // フォントサイズ変更後も古い幅を使わないようキーに含める
            string cacheKey = $"{GUIStyleManager.FontSize}:{label}";
            if (!_fileRowButtonWidths.TryGetValue(cacheKey, out float width))
            {
                width = Mathf.Clamp(
                    GUIStyleManager.Button.CalcSize(new GUIContent(label)).x + 12f,
                    64f,
                    120f);
                _fileRowButtonWidths[cacheKey] = width;
            }
            return width;
        }

        /// <summary>ファイル行アイコンボタンの一辺</summary>
        private const float FileIconButtonSize = 24f;

        /// <summary>
        /// ファイル行の操作アイコン候補（先頭から順に試す）。
        /// 組み込みアイコン名は Unity のバージョンで増減するため、
        /// 実在が確実な名前を複数並べ、どれも取れなければテキスト表示へ落とす。
        /// </summary>
        private static readonly Dictionary<string, string[]> FileActionIconCandidates =
            new Dictionary<string, string[]>
            {
                // インポート: 箱へ入る矢印（実機で意味が合うと確認済み）→ パッケージ系
                { "import", new[] { "Download-Available", "Import", "Package Manager", "SaveAs" } },
                // インポートリストに追加: 素直なプラスを最優先（新規作成系は意味が広すぎる）
                { "add_to_list", new[] { "Toolbar Plus", "CreateAddNew", "Add-Button" } },
                // Explorerで開く: 開いたフォルダ（実機で意味が合うと確認済み）
                { "explorer", new[] { "FolderOpened Icon", "Folder Icon", "Project" } },
                // カテゴリ配下へインポート: 入れ先のフォルダを主役にし、
                // Explorerの「開いたフォルダ」とは閉じたフォルダで区別する。
                // ラベル系はフォルダが取れない場合の次点。
                { "import_under_category", new[] { "Folder Icon", "FilterByLabel", "AssetLabel Icon" } },
                // 直接インポート: 再生ボタンは「実行」に読めるため後回しにし、
                // そのまま取り込む向きの矢印系を優先する。
                { "import_directly", new[] { "SceneLoadIn", "ArrowNavigationRight", "tab_next", "Animation.Play" } },
                // 既定のアプリで開く: 組み込みに合う絵が無かったため自作アイコン
                // （Editor/_icons/open-external.png）を優先し、これは読み込み失敗時の次点。
                // 鎖（Linked）は「リンク/接続」に読めるため外してある。
                { "open_default", new[] { "SceneViewVisibility", "TimelineEye", "EditCollider", "ViewToolZoom", "DefaultAsset Icon", "TextAsset Icon" } },
                // その他の操作（UnityPackage行の三点メニュー）: 組み込みの Menu アイコン。
                // ダークテーマでは d_ プレフィックスが付いて d__Menu になる。
                // 次点は MoreOptions / more 系、最後にペインオプション系。
                { "more", new[] { "_Menu", "MoreOptions", "more", "pane options", "LookDevPaneOption" } },
            };

        /// <summary>ファイル行ボタン用 GUIContent のキャッシュ（キー: 操作:テーマ:ツールチップ）</summary>
        private readonly Dictionary<string, GUIContent> _fileButtonContents =
            new Dictionary<string, GUIContent>();

        /// <summary>
        /// ファイル行の操作ボタン用コンテンツを取得する。
        /// アイコンが取れればアイコン＋ツールチップ、取れなければテキスト＋ツールチップ。
        /// ダークテーマでは d_ プレフィックス付きを優先し、ライトでは無印を優先する。
        /// </summary>
        private GUIContent GetFileButtonContent(string action, string tooltip, string fallbackText)
        {
            bool proSkin = EditorGUIUtility.isProSkin;
            string cacheKey = $"{action}:{(proSkin ? "pro" : "light")}:{tooltip}";
            if (_fileButtonContents.TryGetValue(cacheKey, out var cached)
                && (cached.image != null || !string.IsNullOrEmpty(cached.text)))
            {
                return cached;
            }

            // 既定のアプリで開くは自作アイコンを優先する
            Texture2D? icon = action == "open_default" ? GetOpenExternalIcon() : null;
            if (icon == null && FileActionIconCandidates.TryGetValue(action, out var candidates))
            {
                foreach (string candidate in candidates)
                {
                    string[] names = proSkin
                        ? new[] { "d_" + candidate, candidate }
                        : new[] { candidate, "d_" + candidate };
                    foreach (string name in names)
                    {
                        icon = EditorGUIUtility.FindTexture(name);
                        if (icon != null) break;
                    }
                    if (icon != null) break;
                }
            }

            var content = icon != null
                ? new GUIContent(icon, tooltip)
                : new GUIContent(fallbackText, tooltip);
            _fileButtonContents[cacheKey] = content;
            return content;
        }

        // 自作「外部のアプリで開く」アイコン（箱から右上へ出る矢印）のキャッシュ。
        // ダークテーマ用は Unity の慣習に合わせ d_ プレフィックス付きファイルを使う。
        private static Texture2D? _openExternalIconDark;
        private static Texture2D? _openExternalIconLight;
        private static bool _openExternalIconLoadFailedDark;
        private static bool _openExternalIconLoadFailedLight;

        /// <summary>
        /// 自作アイコンを Editor/_icons から読み込む。
        /// 配置場所の解決は LocalizationService と同じくスクリプト位置基準。
        /// 読み込めなければ null を返し、呼び出し側は組み込みアイコン／アイコン無しへ落とす。
        /// 失敗はドメインリロードまで覚えておき、毎 OnGUI の再検索を避ける
        /// （インポート直後などはリロードで static が初期化されるため再試行される）。
        /// </summary>
        private static Texture2D? GetOpenExternalIcon()
        {
            bool proSkin = EditorGUIUtility.isProSkin;
            var cached = proSkin ? _openExternalIconDark : _openExternalIconLight;
            if (cached != null) return cached;
            if (proSkin ? _openExternalIconLoadFailedDark : _openExternalIconLoadFailedLight)
            {
                return null;
            }

            Texture2D? icon = null;
            try
            {
                var guids = AssetDatabase.FindAssets("AssetItemView t:MonoScript");
                var scriptPath = guids
                    .Select(g => AssetDatabase.GUIDToAssetPath(g))
                    .FirstOrDefault(p => p.Contains("dev.sakurayuki.uniasset")
                        && p.EndsWith("AssetItemView.cs"));
                var editorDir = scriptPath != null
                    ? Path.GetDirectoryName(Path.GetDirectoryName(scriptPath))
                    : null;
                if (!string.IsNullOrEmpty(editorDir))
                {
                    string fileName = proSkin ? "d_open-external.png" : "open-external.png";
                    string iconPath = Path.Combine(editorDir, "_icons", fileName)
                        .Replace("\\", "/");
                    icon = AssetDatabase.LoadAssetAtPath<Texture2D>(iconPath);
                }
            }
            catch
            {
                icon = null;
            }

            if (icon != null)
            {
                if (proSkin) _openExternalIconDark = icon;
                else _openExternalIconLight = icon;
            }
            else if (proSkin) _openExternalIconLoadFailedDark = true;
            else _openExternalIconLoadFailedLight = true;
            return icon;
        }

        /// <summary>メニュー用の「既定のアプリで開く」項目（自作アイコン付き、失敗時は文字のみ）</summary>
        private static GUIContent OpenDefaultMenuContent()
        {
            string label = LocalizationService.Instance.GetString("open_default_application");
            var icon = GetOpenExternalIcon();
            return icon != null ? new GUIContent(label, icon) : new GUIContent(label);
        }

        /// <summary>ファイル行ボタンの幅（アイコンは固定、テキストフォールバックはラベル幅）</summary>
        private float FileButtonWidth(GUIContent content, string fallbackText)
        {
            if (content.image != null || fallbackText.Length <= 1)
            {
                return FileIconButtonSize;
            }
            return FileRowButtonWidth(fallbackText);
        }

        /// <summary>
        /// ファイル1件を1行で描画するための矩形分割。
        /// 左にファイル名（省略表示）、右に操作ボタン群を右寄せで並べる。
        /// buttonRects は呼び出し側で用意した配列へ左から順に書き込む。
        /// </summary>
        private void GetFileRowRects(
            float[] buttonWidths,
            out Rect labelRect,
            Rect[] buttonRects)
        {
            const float spacing = 3f;
            float rowHeight = Mathf.Max(EditorGUIUtility.singleLineHeight + 4f, 22f);
            Rect rowRect = EditorGUILayout.GetControlRect(false, rowHeight);

            float buttonsWidth = 0f;
            for (int i = 0; i < buttonWidths.Length; i++)
            {
                buttonsWidth += buttonWidths[i] + (i > 0 ? spacing : 0f);
            }

            float x = rowRect.xMax - buttonsWidth;
            labelRect = new Rect(
                rowRect.x,
                rowRect.y,
                Mathf.Max(0f, x - spacing - rowRect.x),
                rowRect.height);
            for (int i = 0; i < buttonWidths.Length; i++)
            {
                buttonRects[i] = new Rect(x, rowRect.y, buttonWidths[i], rowRect.height);
                x += buttonWidths[i] + spacing;
            }
        }

        /// <summary>
        /// UnityPackageアイテムの描画
        /// </summary>
        /// <param name="package">パッケージパス</param>
        /// <param name="imagePath">サムネイル画像パス</param>
        /// <param name="category">カテゴリ</param>
        private void CheckAndImportPackage(
            string package,
            string imagePath,
            string category,
            IDatabaseItem databaseItem,
            bool? forceImportToCategoryFolder)
        {
            BoothUpdateCheckService.CheckBeforeImport(
                databaseItem,
                () => UnityPackageServices.ImportPackageAndSetThumbnails(
                    package,
                    imagePath,
                    category,
                    forceImportToCategoryFolder));
        }

        private void DrawUnityPackageItem(string package, string imagePath, string category, IDatabaseItem databaseItem)
        {
            if (!_packageLabelCache.TryGetValue(package, out string labelText))
            {
                string directory = Path.GetDirectoryName(package) ?? string.Empty;
                var parts = directory.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);
                labelText = parts.Length >= 2 &&
                    (Guid.TryParse(parts[parts.Length - 2], out _) || CompactParentPattern.IsMatch(parts[parts.Length - 2]))
                    ? parts.Last() + "/" + Path.GetFileName(package)
                    : string.Join("/", parts.TakeLast(2)) + "/" + Path.GetFileName(package);
                _packageLabelCache[package] = labelText;
            }

            string importLabel = LocalizationService.Instance.GetString("import");
            var importContent = GetFileButtonContent("import", importLabel, importLabel);
            var explorerContent = GetFileButtonContent(
                "explorer",
                LocalizationService.Instance.GetString("open_explorer"),
                "Explorer");
            // 直接見せるのはインポートとExplorerだけ。残りの操作は「…」メニューへ集約する
            var moreContent = GetFileButtonContent(
                "more",
                LocalizationService.Instance.GetString("more_actions") ?? "More Actions",
                "…");
            var buttonRects = new Rect[3];
            GetFileRowRects(
                new[]
                {
                    FileButtonWidth(importContent, importLabel),
                    FileButtonWidth(explorerContent, "Explorer"),
                    FileButtonWidth(moreContent, "…"),
                },
                out Rect labelRect,
                buttonRects);
            Rect importRect = buttonRects[0];

            // ファイル名は1行で省略表示し、フルパスはツールチップに出す
            GUI.Label(labelRect, new GUIContent(labelText, package), GUIStyleManager.EllipsisLabel);

            // ドラッグ開始処理
            if (Event.current.type == EventType.MouseDrag && labelRect.Contains(Event.current.mousePosition))
            {
                DebugLogger.Log($"Started dragging package: {Path.GetFileName(package)}");
                DragAndDrop.PrepareStartDrag();
                var item = new Models.ImportQueueItem
                {
                    PackagePath = package,
                    PackageName = Path.GetFileName(package),
                    ThumbnailPath = imagePath,
                    Category = category,
                    DatabaseItem = databaseItem
                };
                DragAndDrop.SetGenericData("ImportQueueItem", item);
                DragAndDrop.StartDrag(item.PackageName);
                Event.current.Use();
            }

            // 右クリックメニューは発見可能性の補助として従来どおり残す
            if (Event.current.type == EventType.ContextClick
                && (labelRect.Contains(Event.current.mousePosition)
                    || importRect.Contains(Event.current.mousePosition)))
            {
                BuildPackageMenu(package, imagePath, category, databaseItem).ShowAsContext();
                Event.current.Use();
            }

            if (GUI.Button(importRect, importContent, GUIStyleManager.IconButton))
            {
                DebugLogger.Log($"Import button clicked for {package}");
                CheckAndImportPackage(package, imagePath, category, databaseItem, null);
            }

            if (GUI.Button(buttonRects[1], explorerContent, GUIStyleManager.IconButton))
            {
                OpenInExplorer(package);
            }

            if (GUI.Button(buttonRects[2], moreContent, GUIStyleManager.IconButton))
            {
                BuildPackageMenu(package, imagePath, category, databaseItem).DropDown(buttonRects[2]);
            }
        }

        /// <summary>
        /// UnityPackage行の「…」／右クリック共通メニュー（クリック時のみ生成）。
        /// 直接ボタンに出ているインポート・Explorerは含めない。
        /// </summary>
        private GenericMenu BuildPackageMenu(string package, string imagePath, string category, IDatabaseItem databaseItem)
        {
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent(LocalizationService.Instance.GetString("import_under_category")), false, () =>
            {
                DebugLogger.Log($"Menu: Import under category selected for {package}");
                CheckAndImportPackage(package, imagePath, category, databaseItem, true);
            });
            menu.AddItem(new GUIContent(LocalizationService.Instance.GetString("import_directly")), false, () =>
            {
                DebugLogger.Log($"Menu: Import directly selected for {package}");
                CheckAndImportPackage(package, imagePath, category, databaseItem, false);
            });
            menu.AddSeparator("");
            menu.AddItem(new GUIContent(LocalizationService.Instance.GetString("add_to_import_list") ?? "Add to Import List"), false, () =>
            {
                DebugLogger.Log($"Menu: Add to import list selected for {package}");
                ImportQueueService.Instance.Add(package, Path.GetFileName(package), imagePath, category, databaseItem);
                ImportQueueWindow.ShowWindow();
            });
            menu.AddSeparator("");
            menu.AddItem(OpenDefaultMenuContent(), false, () =>
            {
                AssetFileServices.OpenWithDefaultApplication(package);
            });
            return menu;
        }

        private readonly Dictionary<string, string[]> _cachedUnitypackages = new Dictionary<string, string[]>();
        private readonly Dictionary<string, FileTypeGroup[]> _cachedFileTypeGroups = new Dictionary<string, FileTypeGroup[]>();
        private readonly Dictionary<string, PackageDisplayGroups> _cachedPackageDisplayGroups = new Dictionary<string, PackageDisplayGroups>();
        private readonly HashSet<string> _pendingFileDiscoveries = new HashSet<string>();
        private CancellationTokenSource _fileDiscoveryCancellation = new CancellationTokenSource();
        private string _cachedExtensionConfigurationSignature = string.Empty;

        private sealed class FileTypeGroup
        {
            public readonly string TypeKey;
            public readonly string[] Files;

            public FileTypeGroup(string typeKey, string[] files)
            {
                TypeKey = typeKey;
                Files = files;
            }
        }

        private sealed class PackageDisplayGroups
        {
            public readonly string[] MaterialPackages;
            public readonly string[] OtherPackages;

            public PackageDisplayGroups(string[] materialPackages, string[] otherPackages)
            {
                MaterialPackages = materialPackages;
                OtherPackages = otherPackages;
            }
        }

        /// <summary>
        /// アイテム保存場所にある対応ファイルのセクションを描画
        /// </summary>
        /// <param name="itemPaths">アイテムの保存場所</param>
        /// <param name="itemName">アイテム名</param>
        /// <param name="imagePath">サムネイル画像パス</param>
        /// <param name="category">カテゴリ</param>
        private void DrawUnityPackageSection(string[] itemPaths, string itemName, string imagePath, string category, IDatabaseItem databaseItem)
        {
            string configurationSignature = AssetFileExtensionService.GetConfigurationSignature();
            if (!string.Equals(_cachedExtensionConfigurationSignature, configurationSignature, StringComparison.Ordinal))
            {
                _cachedUnitypackages.Clear();
                _cachedFileTypeGroups.Clear();
                _cachedPackageDisplayGroups.Clear();
                _cachedExtensionConfigurationSignature = configurationSignature;
            }

            int pathHash = 17;
            unchecked
            {
                foreach (string path in itemPaths ?? Array.Empty<string>())
                    pathHash = pathHash * 31 + StringComparer.OrdinalIgnoreCase.GetHashCode(path ?? string.Empty);
            }
            string cacheKey = $"{itemName}|{pathHash:X8}|{configurationSignature}";
            if (!_cachedUnitypackages.TryGetValue(cacheKey, out var unityPackages))
            {
                if (_pendingFileDiscoveries.Add(cacheKey))
                    _ = DiscoverFilesAsync(cacheKey, itemPaths ?? Array.Empty<string>());
                return;
            }

            if (unityPackages.Length == 0) return;

            if (!_cachedFileTypeGroups.TryGetValue(cacheKey, out var fileGroups))
            {
                fileGroups = unityPackages
                    .GroupBy(path => AssetFileExtensionService.GetFileTypeKey(Path.GetExtension(path)))
                    .Select(group => new FileTypeGroup(group.Key, group.ToArray()))
                    .OrderBy(group => group.Files.Min(path => AssetFileExtensionService.GetExtensionOrderIndex(Path.GetExtension(path))))
                    .ThenBy(group => group.TypeKey, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                _cachedFileTypeGroups[cacheKey] = fileGroups;
            }

            foreach (var fileGroup in fileGroups)
            {
                DrawFileTypeSection(fileGroup.Files, itemName, imagePath, category, fileGroup.TypeKey, cacheKey, databaseItem);
            }
        }

        private async Task DiscoverFilesAsync(string cacheKey, string[] itemPaths)
        {
            try
            {
                var files = await AssetFileServices.FindFilesFromPathsAsync(
                    itemPaths,
                    AssetFileExtensionService.GetSearchExtensions(),
                    _fileDiscoveryCancellation.Token);
                files = files
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(path => AssetFileExtensionService.GetExtensionOrderIndex(Path.GetExtension(path)))
                    .ThenBy(path => path, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                _cachedUnitypackages[cacheKey] = files;
                ImageServices.RequestRepaint();
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                _pendingFileDiscoveries.Remove(cacheKey);
            }
        }

        /// <summary>
        /// ファイル種別ごとのフォールドアウトを描画
        /// </summary>
        private void DrawFileTypeSection(
            string[] unityPackages,
            string itemName,
            string imagePath,
            string category,
            string fileTypeKey,
            string fileCacheKey,
            IDatabaseItem databaseItem)
        {
            if (unityPackages.Length == 0) return;

            string foldoutKey = $"{itemName}|{fileTypeKey}";

            // フォールドアウトの状態を初期化（キーが存在しない場合）
            if (!_unityPackageFoldouts.ContainsKey(foldoutKey))
            {
                _unityPackageFoldouts[foldoutKey] = false;
            }

            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            {
                // 行全体をクリック可能にするためのボックスを作成
                var boxRect = EditorGUILayout.GetControlRect(
                    false,
                    EditorGUIUtility.singleLineHeight
                );
                var foldoutRect = new Rect(
                    boxRect.x,
                    boxRect.y,
                    EditorGUIUtility.singleLineHeight,
                    boxRect.height
                );
                var labelRect = new Rect(
                    boxRect.x + EditorGUIUtility.singleLineHeight,
                    boxRect.y,
                    boxRect.width - EditorGUIUtility.singleLineHeight,
                    boxRect.height
                );

                // フォールドアウトの状態を更新
                if (Event.current.type == EventType.MouseDown && boxRect.Contains(Event.current.mousePosition))
                {
                    _unityPackageFoldouts[foldoutKey] = !_unityPackageFoldouts[foldoutKey];
                    FoldoutVersion++;
                    DebugLogger.Log($"{fileTypeKey} foldout toggled for {itemName}: {_unityPackageFoldouts[foldoutKey]}");
                    Event.current.Use();
                }

                // フォールドアウトとラベルを描画
                bool newFoldoutValue = EditorGUI.Foldout(
                    foldoutRect,
                    _unityPackageFoldouts[foldoutKey],
                    ""
                );
                if (newFoldoutValue != _unityPackageFoldouts[foldoutKey])
                {
                    _unityPackageFoldouts[foldoutKey] = newFoldoutValue;
                    FoldoutVersion++;
                }
                EditorGUI.LabelField(labelRect, GetFileTypeLabel(fileTypeKey), GUIStyleManager.Label);

                if (_unityPackageFoldouts[foldoutKey])
                {
                    EditorGUI.indentLevel++;

                    var packageDisplayGroups = GetPackageDisplayGroups(fileCacheKey, fileTypeKey, unityPackages);
                    string[] materialPackages = packageDisplayGroups.MaterialPackages;
                    string[] otherPackages = packageDisplayGroups.OtherPackages;

                    int lineIndex = 0;

                    // マテリアルパッケージの描画
                    if (materialPackages.Any())
                    {
                        EditorGUILayout.BeginVertical(EditorStyles.helpBox);
                        EditorGUILayout.LabelField(LocalizationService.Instance.GetString("material"), EditorStyles.miniBoldLabel);

                        for (int i = 0; i < materialPackages.Length; i++)
                        {
                            DrawItemFile(materialPackages[i], imagePath, category, databaseItem);

                            if (i < materialPackages.Length - 1)
                            {
                                var lineRect = EditorGUILayout.GetControlRect(false, 1);
                                Color lineColor = LineColors[lineIndex % LineColors.Length];
                                EditorGUI.DrawRect(lineRect, lineColor);
                                lineIndex++;
                            }
                        }
                        EditorGUILayout.EndVertical();

                        if (otherPackages.Any())
                        {
                            EditorGUILayout.Space(2);
                        }
                    }

                    // その他のパッケージの描画
                    for (int i = 0; i < otherPackages.Length; i++)
                    {
                        DrawItemFile(otherPackages[i], imagePath, category, databaseItem);

                        if (i < otherPackages.Length - 1)
                        {
                            var lineRect = EditorGUILayout.GetControlRect(false, 1);
                            Color lineColor = LineColors[lineIndex % LineColors.Length];
                            EditorGUI.DrawRect(lineRect, lineColor);
                            lineIndex++;
                        }
                    }

                    EditorGUI.indentLevel--;
                }

                // 次のアイテムとの間に余白を追加
                EditorGUILayout.Space(5);
            }
            EditorGUILayout.EndVertical();
        }

        private PackageDisplayGroups GetPackageDisplayGroups(string fileCacheKey, string fileTypeKey, string[] unityPackages)
        {
            if (!string.Equals(fileTypeKey, "unitypackage", StringComparison.OrdinalIgnoreCase))
                return new PackageDisplayGroups(Array.Empty<string>(), unityPackages);

            string cacheKey = $"{fileCacheKey}|{fileTypeKey}";
            if (_cachedPackageDisplayGroups.TryGetValue(cacheKey, out var cachedGroups))
                return cachedGroups;

            var keywords = new[] { "mat", "material", "tex", "texture", "base", "source", "共通" };
            var scoredPackages = unityPackages.Select(package =>
            {
                string fileName = Path.GetFileName(package);
                int score = keywords.Sum(keyword =>
                {
                    int count = 0;
                    int index = 0;
                    while ((index = fileName.IndexOf(keyword, index, StringComparison.OrdinalIgnoreCase)) != -1)
                    {
                        index += keyword.Length;
                        count++;
                    }
                    return count;
                });
                return new { Package = package, Score = score };
            }).ToList();

            int maxScore = scoredPackages.Count > 0 ? scoredPackages.Max(x => x.Score) : 0;
            string[] materialPackages = Array.Empty<string>();
            string[] otherPackages = unityPackages;
            if (maxScore > 0)
            {
                materialPackages = scoredPackages
                    .Where(x => x.Score == maxScore)
                    .Select(x => x.Package)
                    .ToArray();
                otherPackages = scoredPackages
                    .Where(x => x.Score < maxScore)
                    .Select(x => x.Package)
                    .ToArray();
            }

            // パッケージ数が多い場合は、マテリアルだけが過半数になる分類を行わない。
            if (unityPackages.Length > 2 && materialPackages.Length > otherPackages.Length)
            {
                materialPackages = Array.Empty<string>();
                otherPackages = unityPackages;
            }

            var groups = new PackageDisplayGroups(materialPackages, otherPackages);
            _cachedPackageDisplayGroups[cacheKey] = groups;
            return groups;
        }

        private string GetFileTypeLabel(string fileTypeKey)
        {
            switch (fileTypeKey)
            {
                case "unitypackage":
                    return LocalizationService.Instance.GetString("unity_package");
                case "txt":
                    return LocalizationService.Instance.GetString("file_type_txt");
                case "image":
                    return LocalizationService.Instance.GetString("file_type_image");
                case "fbx":
                    return LocalizationService.Instance.GetString("file_type_fbx");
                case "blend":
                    return LocalizationService.Instance.GetString("file_type_blend");
                default:
                    return $".{fileTypeKey}";
            }
        }

        private void DrawItemFile(string filePath, string imagePath, string category, IDatabaseItem databaseItem)
        {
            if (string.Equals(Path.GetExtension(filePath), ".unitypackage", StringComparison.OrdinalIgnoreCase))
            {
                DrawUnityPackageItem(filePath, imagePath, category, databaseItem);
                return;
            }

            DrawOtherFileItem(filePath, databaseItem);
        }

        private void DrawOtherFileItem(string filePath, IDatabaseItem databaseItem)
        {
            string importLabel = LocalizationService.Instance.GetString("import_file");
            var importContent = GetFileButtonContent("import", importLabel, importLabel);
            var explorerContent = GetFileButtonContent(
                "explorer",
                LocalizationService.Instance.GetString("open_explorer"),
                "Explorer");
            // txt・画像行は操作が3つだけなので、三点メニューに集約せず
            // インポート／Explorer／既定のアプリの3アイコンボタンを直接並べる
            var openDefaultContent = GetFileButtonContent(
                "open_default",
                LocalizationService.Instance.GetString("open_default_application"),
                "↗");
            var buttonRects = new Rect[3];
            GetFileRowRects(
                new[]
                {
                    FileButtonWidth(importContent, importLabel),
                    FileButtonWidth(explorerContent, "Explorer"),
                    FileButtonWidth(openDefaultContent, "↗"),
                },
                out Rect labelRect,
                buttonRects);

            // ファイル名は1行で省略表示し、フルパスはツールチップに出す
            GUI.Label(
                labelRect,
                new GUIContent(Path.GetFileName(filePath), filePath),
                GUIStyleManager.EllipsisLabel);

            if (Event.current.type == EventType.ContextClick
                && labelRect.Contains(Event.current.mousePosition))
            {
                BuildOtherFileMenu(filePath).ShowAsContext();
                Event.current.Use();
            }

            // 主操作は従来どおりインポート（フォルダへコピー、更新確認付き）
            if (GUI.Button(buttonRects[0], importContent, GUIStyleManager.IconButton))
            {
                ImportOtherFile(filePath, databaseItem);
            }

            if (GUI.Button(buttonRects[1], explorerContent, GUIStyleManager.IconButton))
            {
                OpenInExplorer(filePath);
            }

            if (GUI.Button(buttonRects[2], openDefaultContent, GUIStyleManager.IconButton))
            {
                AssetFileServices.OpenWithDefaultApplication(filePath);
            }
        }

        /// <summary>
        /// UnityPackage以外のファイル行の右クリックメニュー（クリック時のみ生成）
        /// </summary>
        private static GenericMenu BuildOtherFileMenu(string filePath)
        {
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent(LocalizationService.Instance.GetString("open_explorer")), false, () =>
            {
                OpenInExplorer(filePath);
            });
            menu.AddItem(OpenDefaultMenuContent(), false, () =>
            {
                AssetFileServices.OpenWithDefaultApplication(filePath);
            });
            return menu;
        }

        private static void ImportOtherFile(string filePath, IDatabaseItem databaseItem)
        {
            string destinationFolder = EditorUtility.OpenFolderPanel(
                LocalizationService.Instance.GetString("select_directory"),
                Path.GetDirectoryName(filePath) ?? string.Empty,
                "");

            if (!string.IsNullOrEmpty(destinationFolder))
            {
                string destinationPath = Path.Combine(destinationFolder, Path.GetFileName(filePath));
                bool canCopy = !File.Exists(destinationPath) ||
                    string.Equals(Path.GetFullPath(filePath), Path.GetFullPath(destinationPath), StringComparison.OrdinalIgnoreCase) ||
                    EditorUtility.DisplayDialog(
                        LocalizationService.Instance.GetString("overwrite_file_title"),
                        LocalizationService.Instance.GetString("overwrite_file_message"),
                        LocalizationService.Instance.GetString("ok"),
                        LocalizationService.Instance.GetString("cancel"));

                if (canCopy)
                {
                    BoothUpdateCheckService.CheckBeforeImport(
                        databaseItem,
                        () => CopyFileToFolder(filePath, destinationFolder));
                }
            }
        }

        private static void CopyFileToFolder(string filePath, string destinationFolder)
        {
            if (AssetFileServices.CopyToFolder(filePath, destinationFolder, out _))
                AssetDatabase.Refresh();
        }
        
        /// <summary>
        /// アイテムファイルのキャッシュをリセットします。
        /// </summary>
        public void ResetUnitypackageCache()
        {
            _fileDiscoveryCancellation.Cancel();
            _fileDiscoveryCancellation.Dispose();
            _fileDiscoveryCancellation = new CancellationTokenSource();
            _pendingFileDiscoveries.Clear();
            _cachedUnitypackages.Clear();
            _cachedFileTypeGroups.Clear();
            _cachedPackageDisplayGroups.Clear();
            _packageLabelCache.Clear();
            InvalidatePathExistsCache();
        }
    }
}
