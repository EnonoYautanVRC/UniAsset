// Copyright (c) 2025-2026 sakurayuki

#nullable enable

using System.Collections.Generic;
using UnityEditor;
using UnityEditorAssetBrowser.Helper;
using UnityEditorAssetBrowser.Interfaces;
using UnityEditorAssetBrowser.Services;
using UnityEditorAssetBrowser.ViewModels;
using UnityEditorAssetBrowser.Windows;
using UnityEngine;

namespace UnityEditorAssetBrowser.Views
{
    public class SearchView
    {
        private readonly SearchViewModel _searchViewModel;
        private readonly AssetBrowserViewModel _assetBrowserViewModel;
        private readonly PaginationViewModel _paginationViewModel;
        private readonly AssetItemView _assetItemView;
        private int _lastSelectedTab = -1; // 前回選択されていたタブを記録
        
        // 入力状態管理用
        private readonly Dictionary<string, string> _inputValues = new Dictionary<string, string>();
        private readonly Dictionary<string, string> _committedValues = new Dictionary<string, string>();

        // 詳細検索オーバーレイ用
        // 開閉でヘッダー高さ（一覧の行数）が変わらないよう、詳細検索は
        // レイアウトに参加させず一覧の上に重ねて描く
        private Rect _advancedToggleRect;
        private Rect _advancedOverlayRect;
        private Vector2 _advancedOverlayScrollPosition;

        // Layoutイベント時点で確定させたオーバーレイの描画条件。
        // 開閉・内部スクロールの有無・カテゴリ行の有無はコントロール数を
        // 変えるため、LayoutとRepaintで判定が食い違うとGUILayoutの
        // 状態不整合エラーになる。ヘッダー下端やトグル矩形はRepaintで
        // 実測更新されるので、それらに依存する矩形・スクロール要否も
        // Layout時点の値で固定し、Repaintでは同じ条件で描く
        private bool _overlayLayoutOpen;
        private Rect _overlayLayoutRect;
        private bool _overlayLayoutNeedsScroll;
        private bool _overlayLayoutShowCategoryRows;

        /// <summary>詳細検索オーバーレイが開いているか</summary>
        public bool IsAdvancedSearchOverlayOpen
            => _searchViewModel.SearchCriteria.ShowAdvancedSearch;

        /// <summary>
        /// 詳細検索オーバーレイの矩形（前回描画分）。
        /// オーバーレイ下の一覧へクリック等が透けるのを防ぐために使う
        /// </summary>
        public Rect AdvancedSearchOverlayRect => _advancedOverlayRect;

        public SearchView(
            SearchViewModel searchViewModel,
            AssetBrowserViewModel assetBrowserViewModel,
            PaginationViewModel paginationViewModel,
            AssetItemView assetItemView
        )
        {
            _searchViewModel = searchViewModel;
            _assetBrowserViewModel = assetBrowserViewModel;
            _paginationViewModel = paginationViewModel;
            _assetItemView = assetItemView;
        }

        /// <param name="resultCount">検索結果件数（null なら件数を表示しない）</param>
        public void DrawSearchField(int? resultCount = null)
        {
            // タブが変更された場合の処理
            CheckTabChange();

            EditorGUILayout.BeginVertical(GUIStyleManager.BoxStyle);

            // 基本検索フィールド
            EditorGUILayout.BeginHorizontal();
            var searchLabel = LocalizationService.Instance.GetString("search") + ":";
            var searchLabelWidth = GUIStyleManager.Label.CalcSize(new GUIContent(searchLabel)).x + 5;
            EditorGUILayout.LabelField(searchLabel, GUIStyleManager.Label, GUILayout.Width(searchLabelWidth));
            
            DrawSearchInput(
                _searchViewModel.SearchCriteria.SearchQuery,
                val => _searchViewModel.SearchCriteria.SearchQuery = val,
                "SearchQuery"
            );

            // 詳細検索のトグル
            var advancedSearchLabel = LocalizationService.Instance.GetString("advanced_search");
            var advancedSearchWidth = GUIStyleManager.Label.CalcSize(new GUIContent(advancedSearchLabel)).x + 25; // Toggle needs more space
            var newShowAdvancedSearch = EditorGUILayout.ToggleLeft(
                advancedSearchLabel,
                _searchViewModel.SearchCriteria.ShowAdvancedSearch,
                GUIStyleManager.Label,
                GUILayout.Width(advancedSearchWidth)
            );
            // オーバーレイの表示位置（トグルの下あたり）の基準として記録する
            if (Event.current.type == EventType.Repaint)
            {
                _advancedToggleRect = GUILayoutUtility.GetLastRect();
            }
            if (newShowAdvancedSearch != _searchViewModel.SearchCriteria.ShowAdvancedSearch)
            {
                DebugLogger.Log($"Advanced search toggle: {newShowAdvancedSearch}");
                _searchViewModel.SearchCriteria.ShowAdvancedSearch = newShowAdvancedSearch;
                // 開閉だけではページを戻さない（絞り込み結果が減って
                // 範囲外になった場合は MainView 側のクランプで収まる）
                GUI.changed = true;
            }

            // クリアボタン
            var clearLabel = LocalizationService.Instance.GetString("clear");
            var clearWidth = GUIStyleManager.Button.CalcSize(new GUIContent(clearLabel)).x + 10;
            if (GUILayout.Button(clearLabel, GUIStyleManager.Button, GUILayout.Width(clearWidth)))
            {
                DebugLogger.Log("Clear search button clicked");
                _searchViewModel.ClearSearchCriteria();
                ResetInputBuffers();
                _paginationViewModel.ResetPage();
                GUI.changed = true;
            }

            // ソートボタン
            var sortLabel = LocalizationService.Instance.GetString("sort_order");
            var sortWidth = GUIStyleManager.Button.CalcSize(new GUIContent(sortLabel)).x + 10;
            if (GUILayout.Button(sortLabel, GUIStyleManager.Button, GUILayout.Width(sortWidth)))
            {
                var menu = new GenericMenu();
                menu.AddItem(
                    new GUIContent(LocalizationService.Instance.GetString("sort_updated_desc")),
                    _assetBrowserViewModel.CurrentSortMethod
                        == AssetBrowserViewModel.SortMethod.UpdatedDateDesc,
                    () =>
                        _assetBrowserViewModel.SetSortMethod(
                            AssetBrowserViewModel.SortMethod.UpdatedDateDesc
                        )
                );
                menu.AddItem(
                    new GUIContent(LocalizationService.Instance.GetString("sort_updated_asc")),
                    _assetBrowserViewModel.CurrentSortMethod
                        == AssetBrowserViewModel.SortMethod.UpdatedDateAsc,
                    () =>
                        _assetBrowserViewModel.SetSortMethod(
                            AssetBrowserViewModel.SortMethod.UpdatedDateAsc
                        )
                );
                menu.AddItem(
                    new GUIContent(LocalizationService.Instance.GetString("sort_created_desc")),
                    _assetBrowserViewModel.CurrentSortMethod
                        == AssetBrowserViewModel.SortMethod.CreatedDateDesc,
                    () =>
                        _assetBrowserViewModel.SetSortMethod(
                            AssetBrowserViewModel.SortMethod.CreatedDateDesc
                        )
                );
                menu.AddItem(
                    new GUIContent(LocalizationService.Instance.GetString("sort_created_asc")),
                    _assetBrowserViewModel.CurrentSortMethod
                        == AssetBrowserViewModel.SortMethod.CreatedDateAsc,
                    () =>
                        _assetBrowserViewModel.SetSortMethod(
                            AssetBrowserViewModel.SortMethod.CreatedDateAsc
                        )
                );
                menu.AddItem(
                    new GUIContent(LocalizationService.Instance.GetString("sort_title_asc")),
                    _assetBrowserViewModel.CurrentSortMethod
                        == AssetBrowserViewModel.SortMethod.TitleAsc,
                    () =>
                        _assetBrowserViewModel.SetSortMethod(
                            AssetBrowserViewModel.SortMethod.TitleAsc
                        )
                );
                menu.AddItem(
                    new GUIContent(LocalizationService.Instance.GetString("sort_title_desc")),
                    _assetBrowserViewModel.CurrentSortMethod
                        == AssetBrowserViewModel.SortMethod.TitleDesc,
                    () =>
                        _assetBrowserViewModel.SetSortMethod(
                            AssetBrowserViewModel.SortMethod.TitleDesc
                        )
                );
                menu.AddItem(
                    new GUIContent(LocalizationService.Instance.GetString("sort_author_asc")),
                    _assetBrowserViewModel.CurrentSortMethod
                        == AssetBrowserViewModel.SortMethod.AuthorAsc,
                    () =>
                        _assetBrowserViewModel.SetSortMethod(
                            AssetBrowserViewModel.SortMethod.AuthorAsc
                        )
                );
                menu.AddItem(
                    new GUIContent(LocalizationService.Instance.GetString("sort_author_desc")),
                    _assetBrowserViewModel.CurrentSortMethod
                        == AssetBrowserViewModel.SortMethod.AuthorDesc,
                    () =>
                        _assetBrowserViewModel.SetSortMethod(
                            AssetBrowserViewModel.SortMethod.AuthorDesc
                        )
                );
                menu.AddItem(
                    new GUIContent(LocalizationService.Instance.GetString("sort_booth_id_desc")),
                    _assetBrowserViewModel.CurrentSortMethod
                        == AssetBrowserViewModel.SortMethod.BoothIdDesc,
                    () =>
                        _assetBrowserViewModel.SetSortMethod(
                            AssetBrowserViewModel.SortMethod.BoothIdDesc
                        )
                );
                menu.AddItem(
                    new GUIContent(LocalizationService.Instance.GetString("sort_booth_id_asc")),
                    _assetBrowserViewModel.CurrentSortMethod
                        == AssetBrowserViewModel.SortMethod.BoothIdAsc,
                    () =>
                        _assetBrowserViewModel.SetSortMethod(
                            AssetBrowserViewModel.SortMethod.BoothIdAsc
                        )
                );
                menu.ShowAsContext();
            }

            // 件数ラベルは件数が無いときも空文字で常時描く。
            // 条件付きで描くと、LayoutとRepaintの間に件数が生まれた
            // フレームでコントロール数が食い違い、GUILayoutの
            // 状態不整合エラーになるため（呼び出し側でもLayout時点の
            // 件数で固定しているが、描画側でも条件自体を無くしておく）
            var countLabel = resultCount.HasValue
                ? string.Format(
                    LocalizationService.Instance.GetString("search_result_count"),
                    resultCount.Value)
                : string.Empty;
            var countWidth = GUIStyleManager.Label.CalcSize(new GUIContent(countLabel)).x + 5;
            EditorGUILayout.LabelField(countLabel, GUIStyleManager.Label, GUILayout.Width(countWidth));
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.EndVertical();
        }

        /// <summary>
        /// 詳細検索をオーバーレイとして描く（一覧の上に重ねる）。
        /// レイアウトに参加しないため、開閉してもヘッダー高さ・一覧の
        /// 行数・表示数・ページは変わらない。描画順は最後にすること。
        /// 開きっぱなし運用を維持するため、外側クリックやEscでは閉じず、
        /// 開閉は従来どおり詳細検索トグルで行う（状態復元もそのまま効く）
        /// </summary>
        /// <param name="windowSize">ウィンドウサイズ（端で切れないようクランプに使う）</param>
        /// <param name="headerBottom">ヘッダー下端のY座標（オーバーレイの上端）</param>
        public void DrawAdvancedSearchOverlay(Vector2 windowSize, float headerBottom)
        {
            const float padding = 10f;

            // 描画条件はLayout時点で確定させ、Repaintでも同じ条件で描く。
            // 開閉トグルやタブ切替は入力イベントで状態が変わるため、
            // そのイベントでは前回Layoutの条件のまま描き、次回Layoutから
            // 新しい条件に切り替える（コントロール数の食い違い防止）
            if (Event.current.type == EventType.Layout)
            {
                _overlayLayoutOpen = _searchViewModel.SearchCriteria.ShowAdvancedSearch;
                _overlayLayoutShowCategoryRows = _paginationViewModel.SelectedTab != 0;
                if (_overlayLayoutOpen)
                {
                    // 項目数（アバタータブはカテゴリ・対応アバターなし）から高さを求める
                    int rowCount = _overlayLayoutShowCategoryRows ? 6 : 4;
                    // テキストフィールドの実高さが標準行高より大きい場合に備えて余裕を持たせる
                    float lineHeight = EditorGUIUtility.singleLineHeight + 4f;
                    float spacing = EditorGUIUtility.standardVerticalSpacing;
                    float desiredHeight = rowCount * lineHeight
                        + (rowCount - 1) * spacing
                        + padding * 2f;

                    float width = Mathf.Min(560f, Mathf.Max(280f, windowSize.x - 16f));
                    // 詳細検索トグルの下あたりから出す（未実測時は右寄せ）
                    float anchorX = _advancedToggleRect.width > 0f
                        ? _advancedToggleRect.x
                        : windowSize.x - width - 8f;
                    float x = Mathf.Clamp(anchorX, 8f, Mathf.Max(8f, windowSize.x - width - 8f));
                    float y = headerBottom > 0f ? headerBottom + 2f : 64f;
                    float maxHeight = Mathf.Max(80f, windowSize.y - y - 8f);
                    float height = Mathf.Min(desiredHeight, maxHeight);

                    _overlayLayoutRect = new Rect(x, y, width, height);
                    _overlayLayoutNeedsScroll = desiredHeight > height;
                }
            }

            if (!_overlayLayoutOpen)
            {
                _advancedOverlayRect = default;
                return;
            }

            var rect = _overlayLayoutRect;
            _advancedOverlayRect = rect;

            // 背景と枠で下の一覧と区別する
            GUI.Box(rect, GUIContent.none, GUIStyleManager.BoxStyle);

            GUILayout.BeginArea(new Rect(
                rect.x + padding,
                rect.y + padding,
                rect.width - padding * 2f,
                rect.height - padding * 2f));
            if (_overlayLayoutNeedsScroll)
            {
                _advancedOverlayScrollPosition =
                    EditorGUILayout.BeginScrollView(_advancedOverlayScrollPosition);
            }
            DrawAdvancedSearchFields(_overlayLayoutShowCategoryRows);
            if (_overlayLayoutNeedsScroll)
            {
                EditorGUILayout.EndScrollView();
            }
            GUILayout.EndArea();

            // オーバーレイ内の余白へのクリック・ホイールが下へ透けないよう消費する
            // （項目側で使われたイベントはここでは既にUsedになっている）
            var currentEvent = Event.current;
            if ((currentEvent.type == EventType.MouseDown
                    || currentEvent.type == EventType.MouseUp
                    || currentEvent.type == EventType.ScrollWheel)
                && rect.Contains(currentEvent.mousePosition))
            {
                currentEvent.Use();
            }
        }

        /// <summary>詳細検索の各項目（従来の詳細検索パネルと同一）</summary>
        /// <param name="showCategoryRows">カテゴリ・対応アバター行を出すか
        /// （Layout時点で確定させた判定を渡すこと）</param>
        private void DrawAdvancedSearchFields(bool showCategoryRows)
        {
            float labelWidth = 100f; // Default width, maybe scale it?
            // Let's calculate max label width for alignment if we want to be fancy, but fixed width is probably fine for now if it's wide enough.
            // "対応アバター:" is the longest label.
            var maxLabel = "対応アバター:";
            labelWidth = Mathf.Max(100f, GUIStyleManager.Label.CalcSize(new GUIContent(maxLabel)).x + 5);

            // タイトル検索
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField("タイトル:", GUIStyleManager.Label, GUILayout.Width(labelWidth));
            DrawSearchInput(
                _searchViewModel.SearchCriteria.TitleSearch,
                val => _searchViewModel.SearchCriteria.TitleSearch = val,
                "TitleSearch"
            );
            EditorGUILayout.EndHorizontal();

            // 作者名検索
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField("作者名:", GUIStyleManager.Label, GUILayout.Width(labelWidth));
            DrawSearchInput(
                _searchViewModel.SearchCriteria.AuthorSearch,
                val => _searchViewModel.SearchCriteria.AuthorSearch = val,
                "AuthorSearch"
            );
            EditorGUILayout.EndHorizontal();

            // カテゴリ検索（アバタータブ以外で表示）
            if (showCategoryRows)
            {
                EditorGUILayout.BeginHorizontal();
                EditorGUILayout.LabelField("カテゴリ:", GUIStyleManager.Label, GUILayout.Width(labelWidth));
                DrawSearchInput(
                    _searchViewModel.SearchCriteria.CategorySearch,
                    val => _searchViewModel.SearchCriteria.CategorySearch = val,
                    "CategorySearch"
                );
                EditorGUILayout.EndHorizontal();

                EditorGUILayout.BeginHorizontal();
                EditorGUILayout.LabelField("対応アバター:", GUIStyleManager.Label, GUILayout.Width(labelWidth));
                DrawSearchInput(
                    _searchViewModel.SearchCriteria.SupportedAvatarsSearch,
                    val => _searchViewModel.SearchCriteria.SupportedAvatarsSearch = val,
                    "SupportedAvatarsSearch"
                );
                EditorGUILayout.EndHorizontal();
            }

            // タグ検索
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField("タグ:", GUIStyleManager.Label, GUILayout.Width(labelWidth));
            DrawSearchInput(
                _searchViewModel.SearchCriteria.TagsSearch,
                val => _searchViewModel.SearchCriteria.TagsSearch = val,
                "TagsSearch"
            );
            EditorGUILayout.EndHorizontal();

            // メモ検索
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField("メモ:", GUIStyleManager.Label, GUILayout.Width(labelWidth));
            DrawSearchInput(
                _searchViewModel.SearchCriteria.MemoSearch,
                val => _searchViewModel.SearchCriteria.MemoSearch = val,
                "MemoSearch"
            );
            EditorGUILayout.EndHorizontal();
        }

        public List<IDatabaseItem> GetSearchResult()
        {
            List<IDatabaseItem> totalItems = _paginationViewModel.GetCurrentTabItems(
                () => _assetBrowserViewModel.GetFilteredAvatars(),
                () => _assetBrowserViewModel.GetFilteredItems(),
                () => _assetBrowserViewModel.GetFilteredWorldObjects(),
                () => _assetBrowserViewModel.GetFilteredOthers(),
                () => _assetBrowserViewModel.GetListTabItems()
            );

            return totalItems;
        }

        /// <summary>
        /// ヘッダー右端のメニューボタン（言語・about・インポートリスト・設定・更新を集約）
        /// </summary>
        public void DrawHeaderMenuButton()
        {
            if (!GUILayout.Button("≡", GUIStyleManager.Button, GUILayout.Width(32)))
            {
                return;
            }

            var menu = new GenericMenu();

            // 言語選択（サブメニュー）
            var languages = LocalizationService.Instance.AvailableLanguages;
            var currentLang = LocalizationService.Instance.CurrentLanguage;
            foreach (var language in languages)
            {
                string captured = language;
                menu.AddItem(
                    new GUIContent("language/" + captured),
                    captured == currentLang,
                    () => LocalizationService.Instance.CurrentLanguage = captured);
            }
            menu.AddSeparator("");

            menu.AddItem(
                new GUIContent(LocalizationService.Instance.GetString("about")),
                false,
                () => AboutWindow.ShowWindow());
            menu.AddItem(
                new GUIContent(LocalizationService.Instance.GetString("open_import_list")),
                false,
                () => ImportQueueWindow.ShowWindow());
            menu.AddItem(
                new GUIContent(LocalizationService.Instance.GetString("settings")),
                false,
                () => SettingsWindow.ShowWindow(
                    _assetBrowserViewModel,
                    _searchViewModel,
                    _paginationViewModel));
            menu.AddSeparator("");
            menu.AddItem(
                new GUIContent(LocalizationService.Instance.GetString("update_database")),
                false,
                () =>
                {
                    // データベースを更新
                    DatabaseService.LoadAEDatabase();
                    DatabaseService.LoadKADatabase();
                    DatabaseService.LoadBOOTHLMDatabase();
                    _searchViewModel.SetCurrentTab(_paginationViewModel.SelectedTab);
                    _assetItemView.ResetUnitypackageCache();
                    HandleUtility.Repaint();
                });

            menu.ShowAsContext();
        }

        /// <summary>
        /// タブの変更をチェックし、タブごとの検索条件へ切り替える
        /// 検索条件はタブごとに保持され、タブ切替ではクリアしない
        /// </summary>
        private void CheckTabChange()
        {
            int currentTab = _paginationViewModel.SelectedTab;

            // BOOTHLMデータベースが読み込めていないときはリストタブを無効化してアバタ―タブに戻す
            bool hasListTab = DatabaseService.HasBOOTHLMDatabase();
            if (!hasListTab && currentTab == 4)
            {
                _paginationViewModel.SelectedTab = 0;
                currentTab = 0;
            }

            // 検索条件のタブが表示タブとずれている場合は合わせる
            // （通常のタブ切替では MainView 側で切り替え済み）
            if (_searchViewModel.CurrentTab != currentTab)
            {
                _searchViewModel.SetCurrentTab(currentTab);
            }

            // タブが変更された場合は入力バッファを捨て、
            // 切り替え先タブの検索条件から表示し直す
            if (_lastSelectedTab != -1 && _lastSelectedTab != currentTab)
            {
                ResetInputBuffers();
                GUI.changed = true;
            }

            _lastSelectedTab = currentTab;
        }

        /// <summary>
        /// 検索欄の入力バッファを破棄する
        /// 次回描画時に現在の検索条件から初期化される
        /// </summary>
        public void ResetInputBuffers()
        {
            _inputValues.Clear();
            _committedValues.Clear();
        }

        private void DrawSearchInput(string currentValue, System.Action<string> onValueChanged, string controlName)
        {
            bool autoSearch = EditorPrefs.GetBool("UnityEditorAssetBrowser_AutoSearch", true);
            
            // 初期化または外部変更の検知
            if (!_inputValues.ContainsKey(controlName) || 
                (_committedValues.ContainsKey(controlName) && _committedValues[controlName] != currentValue))
            {
                _inputValues[controlName] = currentValue;
                _committedValues[controlName] = currentValue;
            }

            GUI.SetNextControlName(controlName);

            // Enterキーの検出（TextField描画前に行うことで、TextFieldによるイベント消費の影響を避ける）
            bool enterPressed = Event.current.type == EventType.KeyDown && 
                               (Event.current.keyCode == KeyCode.Return || Event.current.keyCode == KeyCode.KeypadEnter) && 
                               GUI.GetNameOfFocusedControl() == controlName;

            var newValue = EditorGUILayout.TextField(_inputValues[controlName], GUIStyleManager.TextField);
            
            // 入力値を更新
            if (newValue != _inputValues[controlName])
            {
                _inputValues[controlName] = newValue;
            }

            // 自動検索ONの場合、値が変わったら即座にコミットして検索
            if (autoSearch && newValue != currentValue)
            {
                onValueChanged(newValue);
                _committedValues[controlName] = newValue;
                _paginationViewModel.ResetPage();
                GUI.changed = true;
            }
            // 自動検索OFFの場合、Enterキーでコミットして検索
            else if (!autoSearch && enterPressed)
            {
                onValueChanged(_inputValues[controlName]);
                _committedValues[controlName] = _inputValues[controlName];
                _paginationViewModel.ResetPage();
                GUI.changed = true;
                Event.current.Use();
            }
        }
    }
}
