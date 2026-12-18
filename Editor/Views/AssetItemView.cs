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

        /// <summary>詳細カラムの描画幅（パッケージ行の省略計算用。0なら未設定）</summary>
        private float _detailContentWidth;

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
        /// <returns>クリックされたら true</returns>
        public bool DrawItemCard(IDatabaseItem item, float cardWidth, bool selected)
        {
            float padding = 6f;
            float titleHeight = EditorGUIUtility.singleLineHeight * 2f;
            float authorHeight = EditorGUIUtility.singleLineHeight;
            float cardHeight = padding + (cardWidth - padding * 2f) + 4f + titleHeight + authorHeight + padding;

            Rect cardRect = GUILayoutUtility.GetRect(cardWidth, cardHeight, GUILayout.Width(cardWidth), GUILayout.Height(cardHeight));

            if (Event.current.type == EventType.Repaint)
            {
                Color background = selected
                    ? new Color(0.23f, 0.43f, 0.65f, 0.55f)
                    : new Color(0.5f, 0.5f, 0.5f, 0.12f);
                EditorGUI.DrawRect(cardRect, background);
                GUI.Box(cardRect, GUIContent.none, GUIStyleManager.BoxStyle);
            }

            Rect thumbRect = new Rect(
                cardRect.x + padding,
                cardRect.y + padding,
                cardWidth - padding * 2f,
                cardWidth - padding * 2f);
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
            _detailContentWidth = contentWidth;

            float imageSize = Mathf.Clamp(contentWidth - 20f, 120f, 320f);
            DrawItemImage(item, imageSize);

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
        /// アクションボタン（エクスプローラー・Booth）を描画
        /// </summary>
        private void DrawItemActionButtons(string[] itemPaths, int boothItemId, string imagePath)
        {
            EditorGUILayout.Space(5);
            DrawSetFolderThumbnailButton(imagePath);
            string? existingPath = FirstExistingPath(itemPaths);
            DrawExplorerOpenButton(existingPath);

            if (boothItemId > 0)
            {
                DrawBoothOpenButton(boothItemId);
            }

            if (GUILayout.Button(LocalizationService.Instance.GetString("open_import_list"), GUIStyleManager.Button, GUILayout.ExpandWidth(true)))
            {
                ImportQueueWindow.ShowWindow();
            }

            if (existingPath == null)
            {
                EditorGUILayout.HelpBox(LocalizationService.Instance.GetString("download_data_missing"), MessageType.Info);
            }
        }

        /// <summary>
        /// Booth商品ページを開くボタンを描画
        /// </summary>
        private void DrawBoothOpenButton(int boothItemId)
        {
            if (GUILayout.Button(LocalizationService.Instance.GetString("open_product_page"), GUIStyleManager.Button, GUILayout.ExpandWidth(true)))
            {
                Application.OpenURL($"https://booth.pm/ja/items/{boothItemId}");
            }
        }

        /// <summary>
        /// "フォルダにサムネイルを付与"ボタンを描画
        /// </summary>
        private void DrawSetFolderThumbnailButton(string imagePath)
        {
            if (GUILayout.Button(LocalizationService.Instance.GetString("set_folder_thumbnail"), GUIStyleManager.Button, GUILayout.ExpandWidth(true)))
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

        /// <summary>
        /// "Explorerで開く"ボタンの描画
        /// </summary>
        /// <param name="itemPath">存在するアイテムの保存場所（無ければnull）</param>
        private void DrawExplorerOpenButton(string? itemPath)
        {
            if (string.IsNullOrEmpty(itemPath)) return;

            if (GUILayout.Button(LocalizationService.Instance.GetString("open_explorer"), GUIStyleManager.Button, GUILayout.ExpandWidth(true)))
            {
                DebugLogger.Log($"Opening explorer for path: {itemPath}");
                AssetFileServices.OpenInExplorer(itemPath);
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

            // 幅計算（インデントやスクロールバーの余裕を考慮）
            float indentPixels = EditorGUI.indentLevel * 15f;
            float padding = 40f; // コンテナのパディングやマージン
            float viewWidth = EditorGUIUtility.currentViewWidth - indentPixels - padding;
            if (_detailContentWidth > 0f)
            {
                viewWidth = Mathf.Min(viewWidth, _detailContentWidth - indentPixels - padding);
            }

            float fullLabelWidth = GUIStyleManager.Label.CalcSize(new GUIContent(labelText)).x;
            float buttonWidth = 100f;
            float spacing = 20f;
            
            bool isMultiLine = (fullLabelWidth + buttonWidth + spacing) > viewWidth;
            
            // 表示用ラベルとツールチップの準備
            string displayLabel = labelText;
            string tooltip = "";

            // 利用可能なテキスト幅
            float availableTextWidth = isMultiLine ? viewWidth : (viewWidth - buttonWidth - spacing);

            // テキストが幅を超える場合の省略処理
            if (fullLabelWidth > availableTextWidth)
            {
                tooltip = labelText; // 全文をツールチップに設定
                
                // "..." の幅
                float ellipsisWidth = GUIStyleManager.Label.CalcSize(new GUIContent("...")).x;
                float targetWidth = availableTextWidth - ellipsisWidth;
                
                if (targetWidth > 0)
                {
                    // 後ろから文字を足していって幅に収まる最大長を探す
                    // パフォーマンスのため、ある程度推測してから調整する
                    float avgCharWidth = fullLabelWidth / labelText.Length;
                    int approxChars = (int)(targetWidth / avgCharWidth);
                    
                    // 安全マージンをとって開始位置を決定
                    int startIndex = Math.Max(0, labelText.Length - approxChars);
                    string tempText = labelText.Substring(startIndex);
                    
                    // 幅を超えている間、開始位置を後ろにずらす（文字数を減らす）
                    while (GUIStyleManager.Label.CalcSize(new GUIContent(tempText)).x > targetWidth && startIndex < labelText.Length)
                    {
                        startIndex++;
                        tempText = labelText.Substring(startIndex);
                    }
                    
                    // 幅に余裕がある間、開始位置を前にずらす（文字数を増やす）
                    while (startIndex > 0)
                    {
                        string nextTry = labelText.Substring(startIndex - 1);
                        if (GUIStyleManager.Label.CalcSize(new GUIContent(nextTry)).x > targetWidth)
                        {
                            break;
                        }
                        startIndex--;
                        tempText = nextTry;
                    }
                    
                    displayLabel = "..." + tempText;
                }
                else
                {
                    displayLabel = "..."; // 幅が極端に狭い場合
                }
            }

            GUIContent labelContent = new GUIContent(displayLabel, tooltip);
            Rect labelRect;

            if (isMultiLine)
            {
                GUILayout.BeginVertical();
                GUILayout.Label(labelContent, GUIStyleManager.Label);
                labelRect = GUILayoutUtility.GetLastRect();
                GUILayout.BeginHorizontal(GUILayout.ExpandWidth(true));
                GUILayout.FlexibleSpace();
            }
            else
            {
                GUILayout.BeginHorizontal(GUILayout.ExpandWidth(true));
                GUILayout.Label(labelContent, GUIStyleManager.Label);
                labelRect = GUILayoutUtility.GetLastRect();
                GUILayout.FlexibleSpace();
            }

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

            // ボタンの矩形を確保
            var buttonContent = new GUIContent(LocalizationService.Instance.GetString("import"));
            var buttonRect = GUILayoutUtility.GetRect(buttonContent, GUIStyleManager.Button, GUILayout.Width(buttonWidth));

            // 右クリックメニューの表示
            if (Event.current.type == EventType.ContextClick && buttonRect.Contains(Event.current.mousePosition))
            {
                var menu = new GenericMenu();
                menu.AddItem(new GUIContent(LocalizationService.Instance.GetString("import_under_category")), false, () => 
                {
                    DebugLogger.Log($"Context Menu: Import under category selected for {package}");
                    CheckAndImportPackage(package, imagePath, category, databaseItem, true);
                });
                menu.AddItem(new GUIContent(LocalizationService.Instance.GetString("import_directly")), false, () => 
                {
                    DebugLogger.Log($"Context Menu: Import directly selected for {package}");
                    CheckAndImportPackage(package, imagePath, category, databaseItem, false);
                });
                
                menu.AddSeparator("");
                menu.AddItem(new GUIContent(LocalizationService.Instance.GetString("add_to_import_list") ?? "Add to Import List"), false, () => 
                {
                    DebugLogger.Log($"Context Menu: Add to import list selected for {package}");
                    ImportQueueService.Instance.Add(package, Path.GetFileName(package), imagePath, category, databaseItem);
                    ImportQueueWindow.ShowWindow();
                });

                menu.ShowAsContext();
                Event.current.Use();
            }

            // ラベル上での右クリックメニュー
            if (Event.current.type == EventType.ContextClick && labelRect.Contains(Event.current.mousePosition))
            {
                var menu = new GenericMenu();
                menu.AddItem(new GUIContent(LocalizationService.Instance.GetString("add_to_import_list") ?? "Add to Import List"), false, () => 
                {
                    DebugLogger.Log($"Label Context Menu: Add to import list selected for {package}");
                    ImportQueueService.Instance.Add(package, Path.GetFileName(package), imagePath, category, databaseItem);
                    ImportQueueWindow.ShowWindow();
                });
                menu.ShowAsContext();
                Event.current.Use();
            }

            // 右クリックイベントがボタンに干渉しないように制御
            // 右クリック（button 1）のイベント中はGUI.Buttonを実行せず、描画のみ行う
            bool isRightClick = Event.current.button == 1 && buttonRect.Contains(Event.current.mousePosition);
            
            if (isRightClick)
            {
                if (Event.current.type == EventType.Repaint)
                {
                    DebugLogger.Log($"Import button clicked for {package}");
                    GUIStyleManager.Button.Draw(buttonRect, buttonContent, false, false, false, false);
                }
            }
            else
            {
                // 左クリック（通常のボタン動作）
                if (GUI.Button(buttonRect, buttonContent, GUIStyleManager.Button))
                {
                    DebugLogger.Log($"Import button clicked for {package}");
                    CheckAndImportPackage(package, imagePath, category, databaseItem, null);
                }
            }

            GUILayout.EndHorizontal();

            if (isMultiLine)
            {
                GUILayout.EndVertical();
            }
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
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            EditorGUILayout.LabelField(new GUIContent(Path.GetFileName(filePath), filePath), GUIStyleManager.Label);

            EditorGUILayout.BeginVertical();
            if (GUILayout.Button(LocalizationService.Instance.GetString("import_file"), GUIStyleManager.Button, GUILayout.ExpandWidth(true)))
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

            if (GUILayout.Button(LocalizationService.Instance.GetString("open_explorer"), GUIStyleManager.Button, GUILayout.ExpandWidth(true)))
            {
                AssetFileServices.OpenInExplorer(filePath);
            }

            if (GUILayout.Button(LocalizationService.Instance.GetString("open_default_application"), GUIStyleManager.Button, GUILayout.ExpandWidth(true)))
            {
                AssetFileServices.OpenWithDefaultApplication(filePath);
            }
            EditorGUILayout.EndVertical();
            EditorGUILayout.EndVertical();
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
