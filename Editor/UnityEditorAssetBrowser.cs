// Copyright (c) 2025-2026 sakurayuki

#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditorAssetBrowser.Models;
using UnityEditorAssetBrowser.Services;
using UnityEditorAssetBrowser.ViewModels;
using UnityEditorAssetBrowser.Views;
using UnityEngine;

namespace UnityEditorAssetBrowser
{
    /// <summary>
    /// Unity Editor用のアセットブラウザーウィンドウ
    /// AvatarExplorerとKonoAssetのデータベースを統合して表示・管理する
    /// </summary>
    public class UnityEditorAssetBrowser : EditorWindow
    {
        #region Fields
        /// <summary>ページネーション情報</summary>
        private readonly PaginationInfo _paginationInfo = new();

        /// <summary>ページネーションのViewModel</summary>
        private PaginationViewModel _paginationViewModel = null!;

        /// <summary>アセットブラウザーのViewModel</summary>
        private AssetBrowserViewModel _assetBrowserViewModel = null!;

        /// <summary>検索のViewModel</summary>
        private SearchViewModel _searchViewModel = null!;

        /// <summary>検索ビュー</summary>
        private SearchView _searchView = null!;

        /// <summary>ページネーションビュー</summary>
        private PaginationView _paginationView = null!;

        /// <summary>メインビュー</summary>
        private MainView _mainView = null!;

        /// <summary>アセットアイテムビュー</summary>
        private AssetItemView _assetItemView = null!;

        /// <summary>最後に保存した表示状態の指紋（変更検知用）</summary>
        private UiStateFingerprint _savedFingerprint;
        private bool _hasSavedFingerprint;
        private double _lastUiStateSaveTime;

        /// <summary>
        /// 表示状態の変更検知用の軽量な指紋
        /// 検索条件の変更は SearchCriteria.Version の変化で拾う
        /// （クエリ・詳細検索の変更で進む。フィルターはUIから変更できないため
        ///   OnDisable 時の無条件保存で拾う）
        /// </summary>
        private struct UiStateFingerprint : IEquatable<UiStateFingerprint>
        {
            public int Tab;
            public int Page;
            public int CriteriaVersion;
            public int ListId;
            public int ListType;
            public int FoldoutVersion;
            public float ScrollX;
            public float ScrollY;

            public bool Equals(UiStateFingerprint other)
                => Tab == other.Tab
                   && Page == other.Page
                   && CriteriaVersion == other.CriteriaVersion
                   && ListId == other.ListId
                   && ListType == other.ListType
                   && FoldoutVersion == other.FoldoutVersion
                   && ScrollX.Equals(other.ScrollX)
                   && ScrollY.Equals(other.ScrollY);

            public override bool Equals(object? obj)
                => obj is UiStateFingerprint other && Equals(other);

            public override int GetHashCode()
                => HashCode.Combine(Tab, Page, CriteriaVersion, ListId, ListType, FoldoutVersion, ScrollX, ScrollY);
        }
        #endregion

        #region Unity Editor Window Methods
        /// <summary>
        /// メニューからウィンドウを表示する
        /// </summary>
        [MenuItem("Window/Unity Editor Asset Browser")]
        public static void ShowWindow()
        {
            var window = GetWindow<UnityEditorAssetBrowser>();
            window.titleContent = new GUIContent(LocalizationService.Instance.GetString("window_title") ?? "Asset Browser");
            window.Show();
            Helper.DebugLogger.Log("UnityEditorAssetBrowser window shown.");
        }

        /// <summary>
        /// ウィンドウが有効になった時の処理
        /// </summary>
        private void OnEnable()
        {
            Helper.DebugLogger.Log("UnityEditorAssetBrowser OnEnable called.");
            titleContent = new GUIContent(LocalizationService.Instance.GetString("window_title") ?? "Asset Browser");
            LocalizationService.Instance.OnLanguageChanged += UpdateTitle;
            ImageServices.RegisterRepaintTarget(this);

            // 除外フォルダ初期化と合成済みリスト保存
            ExcludeFolderService.InitializeDefaultExcludeFolders();

            var combined = new List<string>();

            var prefs = ExcludeFolderService.LoadPrefs();
            if (prefs != null)
            {
                combined.AddRange(prefs.userFolders);
                combined.AddRange(prefs.enabledDefaults);
            }
            
            ExcludeFolderService.SaveCombinedExcludePatterns(combined);

            InitializeCategoryAssetTypes();
            InitializeServices();
            InitializeViewModels();
            InitializeViews();
            RestoreUiState();

            // バージョンチェックを実行
            try
            {
                VersionUpdateService.CheckForUpdates();
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"Version check failed: {ex.Message}");
            }
        }

        /// <summary>
        /// サービスの初期化
        /// </summary>
        private void InitializeServices()
        {
            DatabaseService.LoadSettings();
        }

        /// <summary>
        /// ViewModelの初期化
        /// </summary>
        private void InitializeViewModels()
        {
            _paginationViewModel = new PaginationViewModel(_paginationInfo);
            _searchViewModel = new SearchViewModel(DatabaseService.GetAEDatabase());
            _assetBrowserViewModel = new AssetBrowserViewModel(
                DatabaseService.GetAEDatabase(),
                DatabaseService.GetKAAvatarsDatabase(),
                DatabaseService.GetKAWearablesDatabase(),
                DatabaseService.GetKAWorldObjectsDatabase(),
                DatabaseService.GetKAOtherAssetsDatabase(),
                DatabaseService.GetBOOTHLMDatabase(),
                _paginationInfo,
                _searchViewModel
            );
            _assetBrowserViewModel.Initialize();
            _assetItemView = new AssetItemView();

            // ViewModelをDatabaseServiceに登録して、DB更新時にViewModelも更新されるようにする
            DatabaseService.SetViewModels(_assetBrowserViewModel, _searchViewModel, _paginationViewModel);
        }

        /// <summary>
        /// Viewの初期化
        /// </summary>
        private void InitializeViews()
        {
            _searchView = new SearchView(
                _searchViewModel,
                _assetBrowserViewModel,
                _paginationViewModel,
                _assetItemView
            );
            _paginationView = new PaginationView(_paginationViewModel);
            _mainView = new MainView(
                _searchViewModel,
                _paginationViewModel,
                _searchView,
                _paginationView,
                _assetItemView,
                _assetBrowserViewModel
            );
        }

        /// <summary>
        /// ウィンドウが無効になった時の処理
        /// </summary>
        private void OnDisable()
        {
            // ドメインリロード前にも呼ばれるため、ここで確実に保存する
            SaveUiState();
            LocalizationService.Instance.OnLanguageChanged -= UpdateTitle;
            ImageServices.UnregisterRepaintTarget(this);
        }

        /// <summary>
        /// SessionState に保存されていた表示状態を復元する
        /// スクリプトを含むパッケージのインポートでドメインリロードが起きても、
        /// タブ・ページ・検索条件・スクロール位置・選択中リストが戻る
        /// </summary>
        private void RestoreUiState()
        {
            var state = UiStateStore.Load();
            if (state == null) return;

            int tab = Math.Clamp(state.selectedTab, 0, 4);
            // BOOTHLM未設定でリストタブを復元しても表示できないため先頭タブへ戻す
            if (tab == 4 && string.IsNullOrEmpty(DatabaseService.GetBOOTHLMDataPath()))
            {
                tab = 0;
            }

            _paginationViewModel.SelectedTab = tab;
            // 総ページ数でのクランプは表示時（MainView）に行う
            _paginationViewModel.RestorePage(state.currentPage);
            _searchViewModel.RestoreTabCriteria(tab, UiStateStore.ToCriteriaDictionary(state));

            _assetBrowserViewModel.CurrentList = state.hasCurrentList
                ? DatabaseService.GetBOOTHLMLists()
                    .FirstOrDefault(list => list.Id == state.currentListId
                                            && (int)list.Type == state.currentListType)
                : null;

            _mainView.ScrollPosition = new Vector2(
                SanitizeScroll(state.scrollX),
                SanitizeScroll(state.scrollY));
            _assetItemView.RestoreOpenFoldouts(state.openMemoFoldouts, state.openPackageFoldouts);

            _savedFingerprint = CaptureFingerprint();
            _hasSavedFingerprint = true;
            _lastUiStateSaveTime = EditorApplication.timeSinceStartup;
        }

        private static float SanitizeScroll(float value)
            => float.IsNaN(value) || float.IsInfinity(value) ? 0f : Math.Max(0f, value);

        private UiStateFingerprint CaptureFingerprint()
        {
            var list = _assetBrowserViewModel.CurrentList;
            var scroll = _mainView.ScrollPosition;
            return new UiStateFingerprint
            {
                Tab = _paginationViewModel.SelectedTab,
                Page = _paginationViewModel.CurrentPage,
                CriteriaVersion = _searchViewModel.SearchCriteria.Version,
                ListId = list?.Id ?? -1,
                ListType = list != null ? (int)list.Type : -1,
                FoldoutVersion = _assetItemView.FoldoutVersion,
                ScrollX = scroll.x,
                ScrollY = scroll.y,
            };
        }

        /// <summary>
        /// 現在の表示状態を SessionState へ保存する
        /// </summary>
        private void SaveUiState()
        {
            if (_mainView == null || _paginationViewModel == null
                || _searchViewModel == null || _assetBrowserViewModel == null
                || _assetItemView == null)
            {
                return;
            }

            UiStateStore.Save(UiStateStore.Capture(
                _paginationViewModel.SelectedTab,
                _paginationViewModel.CurrentPage,
                _mainView.ScrollPosition,
                _assetBrowserViewModel.CurrentList,
                _searchViewModel.CaptureTabCriteria(),
                _assetItemView.CaptureOpenMemoFoldouts(),
                _assetItemView.CaptureOpenPackageFoldouts()));

            _savedFingerprint = CaptureFingerprint();
            _hasSavedFingerprint = true;
            _lastUiStateSaveTime = EditorApplication.timeSinceStartup;
        }

        /// <summary>
        /// 表示状態が変わっていたら保存する
        /// 描画経路で呼ばれるため、指紋比較のみで判定し保存は間引く
        /// </summary>
        private void SaveUiStateIfChanged()
        {
            var fingerprint = CaptureFingerprint();
            if (_hasSavedFingerprint && fingerprint.Equals(_savedFingerprint)) return;
            if (EditorApplication.timeSinceStartup - _lastUiStateSaveTime < 0.25) return;
            SaveUiState();
        }

        private void UpdateTitle()
        {
            titleContent = new GUIContent(LocalizationService.Instance.GetString("window_title"));
            Repaint();
        }

        /// <summary>
        /// 画像キャッシュの更新（非推奨 - 新しい実装では自動管理）
        /// 新しい実装では表示時に自動的に必要な画像のみ読み込まれる
        /// </summary>
        private void UpdateImageCache()
        {
            // 新しい実装では画像キャッシュは表示時に自動管理されるため、
            // ここではキャッシュクリアのみ実行
            ImageServices.Instance.ClearCache();
        }

        /// <summary>
        /// GUIの描画処理
        /// </summary>
        private void OnGUI()
        {
            _mainView.DrawMainWindow(position.size);
            SaveUiStateIfChanged();
        }

        /// <summary>
        /// カテゴリごとのアセットタイプ設定を初期化
        /// EditorPrefsから値を読み込むか、デフォルト値を設定する
        /// </summary>
        private void InitializeCategoryAssetTypes()
        {
            // 初期値の設定
            var defaultTypes = new Dictionary<string, int>
            {
                { "アバター", (int)AssetTypeConstants.Avatar },
                { "衣装", (int)AssetTypeConstants.AvatarRelated },
                { "テクスチャ", (int)AssetTypeConstants.AvatarRelated },
                { "ギミック", (int)AssetTypeConstants.AvatarRelated },
                { "アクセサリー", (int)AssetTypeConstants.AvatarRelated },
                { "髪型", (int)AssetTypeConstants.AvatarRelated },
                { "アニメーション", (int)AssetTypeConstants.AvatarRelated },
                { "ツール", (int)AssetTypeConstants.Other },
                { "シェーダー", (int)AssetTypeConstants.Other },
            };

            // 指定された順序のカテゴリの初期化
            var orderedCategories = new[]
            {
                "アバター",
                "衣装",
                "テクスチャ",
                "ギミック",
                "アクセサリー",
                "髪型",
                "アニメーション",
                "ツール",
                "シェーダー",
            };

            foreach (var category in orderedCategories)
            {
                var key = "UnityEditorAssetBrowser_CategoryAssetType_" + category;
                if (!EditorPrefs.HasKey(key) && defaultTypes.ContainsKey(category))
                {
                    EditorPrefs.SetInt(key, defaultTypes[category]);
                }
            }

            // その他のカテゴリの初期化
            var aeDatabase = DatabaseService.GetAEDatabase();
            if (aeDatabase != null)
            {
                var otherCategories = aeDatabase.Items
                    .Select(item => item.GetAECategoryName())
                    .Distinct()
                    .Where(category => !orderedCategories.Contains(category))
                    .OrderBy(category => category);

                foreach (var category in otherCategories)
                {
                    var key = "UnityEditorAssetBrowser_CategoryAssetType_" + category;
                    if (!EditorPrefs.HasKey(key))
                    {
                        var defaultValue = GetDefaultAssetTypeForCategory(category);
                        EditorPrefs.SetInt(key, defaultValue);
                    }
                }
            }
        }

        /// <summary>
        /// カテゴリのデフォルトアセットタイプを取得
        /// </summary>
        /// <param name="category">カテゴリ名</param>
        /// <returns>デフォルトのアセットタイプのインデックス</returns>
        private int GetDefaultAssetTypeForCategory(string category)
        {
            return IsWorldCategory(category) ? (int)AssetTypeConstants.World : (int)AssetTypeConstants.Other;
        }
        #endregion

        #region Helper Methods
        /// <summary>
        /// カテゴリーがワールド関連かどうかを判定
        /// </summary>
        /// <param name="category">カテゴリー名</param>
        /// <returns>ワールド関連の場合true</returns>
        private bool IsWorldCategory(string category)
        {
            return AssetItem.IsWorldCategory(category);
        }
        #endregion
    }
}
