// Copyright (c) 2025-2026 sakurayuki

#nullable enable

using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditorAssetBrowser.Helper;
using UnityEditorAssetBrowser.Interfaces;
using UnityEditorAssetBrowser.Models;
using UnityEditorAssetBrowser.Services;
using UnityEditorAssetBrowser.ViewModels;
using UnityEngine;

namespace UnityEditorAssetBrowser.Views
{
    /// <summary>
    /// メインウィンドウの表示を管理するビュー
    /// アバター、アバター関連アセット、ワールドアセット、その他のタブ切り替えと表示を制御する
    /// </summary>
    public class MainView
    {
        /// <summary>検索のViewModel</summary>
        private readonly SearchViewModel _searchViewModel;

        /// <summary>ページネーションのViewModel</summary>
        private readonly PaginationViewModel _paginationViewModel;

        /// <summary>検索ビュー</summary>
        private readonly SearchView _searchView;

        /// <summary>ページネーションビュー</summary>
        private readonly PaginationView _paginationView;

        /// <summary>アセットアイテムビュー</summary>
        private readonly AssetItemView _assetItemView;

        /// <summary>アセットブラウザービューモデル</summary>
        private readonly AssetBrowserViewModel _assetBrowserViewModel;

        /// <summary>スクロール位置（一覧カラム）</summary>
        private Vector2 _scrollPosition;

        /// <summary>スクロール位置（詳細カラム）</summary>
        private Vector2 _detailScrollPosition;

        /// <summary>選択中アイテム（詳細カラムに表示）</summary>
        private IDatabaseItem? _selectedItem;

        /// <summary>スクロール位置（表示状態の保存・復元用）</summary>
        public Vector2 ScrollPosition
        {
            get => _scrollPosition;
            set => _scrollPosition = value;
        }
        
        /// <summary> アイテムのキャッシュ</summary>
        private List<IDatabaseItem>? _cachedItems = null;

        // _cachedItems を計算した時点の条件（いずれかが変わったら再計算）
        private SearchCriteria? _cachedCriteria;
        private int _cachedCriteriaVersion = -1;
        private int _cachedTab = -1;
        private AssetBrowserViewModel.SortMethod _cachedSortMethod;
        private int _cachedDatabaseGeneration = -1;
        private int _cachedCategoryGeneration = -1;
        private BOOTHLMList? _cachedList;
        // Layoutイベント時点で確定させた検索結果件数。
        // 件数ラベルは null かどうかで描画有無が変わるため、Layoutと
        // Repaintで判定が食い違うとGUILayoutの状態不整合エラーになる。
        // アイテムキャッシュは検索欄の描画後に再計算されるので、
        // Layout時点でキャッシュが無くてもRepaint時点では件数が
        // 存在する、という食い違いが起き得る。件数の有無は
        // Layout時点の値で固定し、Repaintでは同じ判定を使う
        private int? _layoutResultCount;
        private List<IDatabaseItem> _cachedPageItems = new List<IDatabaseItem>();
        private List<IDatabaseItem>? _pageSource;
        private int _cachedPage = -1;
        private int _cachedItemsPerPage = -1;

        // カラム区切り（スプリッター）
        private const string PREFS_KEY_DETAIL_WIDTH = "UnityEditorAssetBrowser_DetailColumnWidth";
        private const float SplitterWidth = 6f;
        private const float MinLeftColumnWidth = 320f;
        private const float MinRightColumnWidth = 260f;
        private const float MaxRightColumnWidth = 720f;
        private float? _detailColumnWidth;
        private bool _draggingSplitter;
        private float _splitterDragStartX;
        private float _splitterDragStartWidth;

        // 表示数の自動調整
        private const int MinItemsPerPage = 6;
        private const int MaxItemsPerPage = 120;
        private const float GridSpacing = 8f;
        private float _headerBottom;
        // 一覧スクロールビューの実測高さ（2カラム時）。見積もりとの差で
        // 行数が1行分ずれるのを防ぐため、描画できた実寸を次フレームから使う
        private float _measuredListHeight;
        // リスト選択画面のスクロールビュー実測高さ（同上）
        private float _measuredListSelectionHeight;
        // リスト内表示の「戻る」ボタン＋余白の実測高さ（初期値は見積もり）。
        // 一覧スクロールビューの中にあるため、グリッドに使える高さから引く
        private float _measuredBackButtonHeight = 34f;
        // リスト選択画面の1行の高さ（標準100px、余り配分・詰めで前後する）
        private const float ListRowHeight = 100f;
        private float _effectiveListRowHeight = ListRowHeight;
        // 表示数自動調整の適用先（画面が切り替わった直後は、復元した
        // ページ番号をそのまま使う。旧画面の表示数で先頭位置を換算すると
        // 復元ページがずれてしまうため、位置保持は同一画面内の変化だけに限る）
        private int _dynamicPageContextKind = -1; // 0: アイテムグリッド / 1: リスト選択
        private int _dynamicPageContextTab = -1;
        private int _dynamicPageContextListId = -1;
        private int _dynamicPageContextListType = -1;
        private int _appliedItemsPerPage;
        // 行を詰めて収める場合のカード高さ（通常は標準のカード高さ）
        private float _effectiveCardHeight;
        // 1行増やすために許容するカード高さの詰め幅の上限
        private const float MaxCardSqueeze = 32f;
        // 横方向も同様に、余りをカード幅へ配分した実カード幅と列数。
        // 表示数計算と描画で同じ値を使うため、ここに保持する
        private float _effectiveCardWidth;
        private int _gridColumns = 1;
        // カード幅を設定値からずらしてよい上限（詰め・広げ共通）。
        // 縦の詰め幅上限 32px と揃えつつ、小さいアイテムサイズでは
        // 設定値の 20% までに抑えて極端な変形を避ける
        private const float MaxCardWidthDeviation = 32f;
        private const float MaxCardWidthDeviationRatio = 0.2f;

        /// <summary>
        /// コンストラクタ
        /// </summary>
        /// <param name="searchViewModel">検索のViewModel</param>
        /// <param name="paginationViewModel">ページネーションのViewModel</param>
        /// <param name="searchView">検索ビュー</param>
        /// <param name="paginationView">ページネーションビュー</param>
        public MainView(
            SearchViewModel searchViewModel,
            PaginationViewModel paginationViewModel,
            SearchView searchView,
            PaginationView paginationView,
            AssetItemView assetItemView,
            AssetBrowserViewModel assetBrowserViewModel

        )
        {
            _searchViewModel = searchViewModel;
            _paginationViewModel = paginationViewModel;
            _searchView = searchView;
            _paginationView = paginationView;
            _assetItemView = assetItemView;
            _assetBrowserViewModel = assetBrowserViewModel;

            // ページ切り替え時にスクロールを先頭へ戻す
            _paginationViewModel.OnPageChanged += () =>
            {
                _scrollPosition = Vector2.zero;
                InvalidatePageCache();
                _assetItemView.InvalidatePathExistsCache();
            };

            _assetBrowserViewModel.SortMethodChanged += () =>
            {
                if (_cachedItems == null) return;
                // 全件の再フィルタはせず、キャッシュ済みリストの再ソートのみ行う
                _cachedItems = _assetBrowserViewModel.SortItems(_cachedItems);
                _cachedSortMethod = _assetBrowserViewModel.CurrentSortMethod;
                InvalidatePageCache();
            };

            DatabaseService.OnPathChanged += () =>
            {
                _cachedItems = null;
                InvalidatePageCache();
            };
        }

        /// <summary>
        /// メインウィンドウの描画
        /// </summary>
        /// <param name="windowSize">ウィンドウサイズ（カラム幅の計算用）</param>
        public void DrawMainWindow(Vector2 windowSize)
        {
            EditorGUILayout.BeginVertical();
            EditorGUILayout.Space(4);

            // リストタブ選択中にBOOTHLMが無効化された場合など、
            // 表示できないタブが選択されたままにならないよう先頭へ戻す
            if (_paginationViewModel.SelectedTab == 4 && !DatabaseService.HasBOOTHLMDatabase())
            {
                _paginationViewModel.SelectedTab = 0;
                _searchViewModel.SetCurrentTab(0);
            }

            bool isListSelection = _paginationViewModel.SelectedTab == 4
                && _assetBrowserViewModel.CurrentList == null;

            // ヘッダー1段目: タブ群 + メニュー
            EditorGUILayout.BeginHorizontal();
            DrawTabBar();
            _searchView.DrawHeaderMenuButton();
            EditorGUILayout.EndHorizontal();

            // ヘッダー2段目: 検索 + 件数（件数は前回計算分。検索直後は次フレームで追従）。
            // 件数ラベルの描画有無はLayout時点で確定させ、Repaintでも
            // 同じ判定を使う（下のキャッシュ再計算でLayoutとRepaintの
            // 間に件数が生まれると、コントロール数が食い違って
            // "Getting control N's position in a group with only N controls
            // when doing repaint" になるため）
            if (Event.current.type == EventType.Layout)
            {
                _layoutResultCount = isListSelection ? null : _cachedItems?.Count;
            }
            _searchView.DrawSearchField(_layoutResultCount);

            // 一覧に使える高さの計算用に、ヘッダー下端を実測しておく
            // （詳細検索はオーバーレイ表示のため、開閉でこの値は変わらない）
            if (Event.current.type == EventType.Repaint)
            {
                _headerBottom = GUILayoutUtility.GetLastRect().yMax;
            }

            if (IsItemCacheDirty())
            {
                _cachedItems = _searchView.GetSearchResult();
                RememberItemCacheKey();
                InvalidatePageCache();
                // 表示アイテムが変わるタイミングでパス存在判定も取り直す
                _assetItemView.InvalidatePathExistsCache();
            }

            if (_cachedItems != null)
            {
                // 復元したページが総ページ数を超えていたら範囲内に収める
                // （リスト選択画面では件数が実態と合わないため対象外）
                if (!isListSelection)
                {
                    _paginationViewModel.ClampPageToItemCount(_cachedItems.Count);
                }

                // 詳細検索オーバーレイの下にある一覧へ、クリック・ホイール等が
                // 透けないようにする。IMGUIは描画順にイベントを処理するため、
                // オーバーレイを最後に描くだけでは下側が先に反応してしまう。
                // オーバーレイ矩形内（前回描画分）の対象イベントはコンテンツ
                // 描画中だけUsedに差し替え、オーバーレイ描画前に戻す
                var currentEvent = Event.current;
                EventType shieldedType = currentEvent.type;
                bool shieldContent = _searchView.IsAdvancedSearchOverlayOpen
                    && IsOverlayShieldedEvent(shieldedType)
                    && _searchView.AdvancedSearchOverlayRect.Contains(currentEvent.mousePosition);
                if (shieldContent)
                {
                    currentEvent.type = EventType.Used;
                }
                DrawContentArea(_cachedItems, windowSize, isListSelection);
                if (shieldContent)
                {
                    currentEvent.type = shieldedType;
                }
            }

            EditorGUILayout.EndVertical();

            // 詳細検索はレイアウトに参加させず、一覧の上に重ねて最後に描く。
            // 開閉してもヘッダー高さ・一覧の行数・表示数・ページは変わらない
            _searchView.DrawAdvancedSearchOverlay(windowSize, _headerBottom);
        }

        /// <summary>詳細検索オーバーレイの下へ透けさせないイベント種別か</summary>
        private static bool IsOverlayShieldedEvent(EventType type)
        {
            return type == EventType.MouseDown
                || type == EventType.MouseUp
                || type == EventType.MouseDrag
                || type == EventType.ScrollWheel
                || type == EventType.DragUpdated
                || type == EventType.DragPerform;
        }

        /// <summary>
        /// タブバーの描画
        /// </summary>
        private void DrawTabBar()
        {
            bool hasListTab = DatabaseService.HasBOOTHLMDatabase();

            // 表示用インデックスと実際のタブIDを分離して管理
            var tabIds = new List<int> { 0, 1, 2, 3 };
            var tabs = new List<string>
            {
                LocalizationService.Instance.GetString("tab_avatar"),
                LocalizationService.Instance.GetString("tab_avatar_assets"),
                LocalizationService.Instance.GetString("tab_world_assets"),
                LocalizationService.Instance.GetString("tab_others"),
            };

            if (hasListTab)
            {
                tabIds.Add(4);
                tabs.Add(_assetBrowserViewModel.CurrentList != null
                    ? _assetBrowserViewModel.CurrentList.Title
                    : LocalizationService.Instance.GetString("tab_list"));
            }

            int currentDisplayIndex = tabIds.IndexOf(_paginationViewModel.SelectedTab);
            if (currentDisplayIndex < 0) currentDisplayIndex = 0; // 不正値は先頭に戻す

            int newDisplayIndex = GUILayout.SelectionGrid(currentDisplayIndex, tabs.ToArray(), tabs.Count, GUIStyleManager.TabButton, GUILayout.ExpandWidth(true));
            int newTab = tabIds[newDisplayIndex];

            if (newTab != _paginationViewModel.SelectedTab)
            {
                DebugLogger.Log($"Tab switched: {_paginationViewModel.SelectedTab} -> {newTab}");
                
                // リストタブ以外をクリックした場合は、選択中リストをリセット（オプション）
                // ここではリセットせず、リストタブに戻った時に再表示できるようにする
                // ただしリストタブ(4)を選択した時、リスト未選択ならリスト一覧に戻る挙動は MainView.DrawContentArea で制御される

                _paginationViewModel.SelectedTab = newTab;
                _paginationViewModel.ResetPage();
                _searchViewModel.SetCurrentTab(newTab);
                if (EditorWindow.focusedWindow != null) EditorWindow.focusedWindow.Repaint();
            }
        }

        /// <summary>
        /// コンテンツエリアの描画（左: 一覧グリッド / 右: 詳細の2カラム）
        /// </summary>
        private void DrawContentArea(List<IDatabaseItem> totalItems, Vector2 windowSize, bool isListSelection)
        {
            if (isListSelection)
            {
                var filteredLists = GetFilteredLists();
                float selectionHeight = _measuredListSelectionHeight > 0f
                    ? _measuredListSelectionHeight
                    : EstimateListHeight(windowSize.y);
                UpdateListSelectionItemsPerPage(selectionHeight);
                _paginationViewModel.ClampPageToItemCount(filteredLists.Count);

                _scrollPosition = EditorGUILayout.BeginScrollView(
                    _scrollPosition,
                    GUILayout.ExpandHeight(true));
                DrawListSelectionView(filteredLists);
                EditorGUILayout.EndScrollView();
                MeasureScrollViewHeight(ref _measuredListSelectionHeight);
                if (filteredLists.Count > 0)
                {
                    _paginationView.DrawPaginationButtons(filteredLists.Count);
                }
                return;
            }

            float viewWidth = windowSize.x > 0f ? windowSize.x : EditorGUIUtility.currentViewWidth;
            bool twoColumn = viewWidth >= 760f;
            float rightWidth = GetDetailColumnWidth(viewWidth);
            float leftWidth = twoColumn
                ? viewWidth - rightWidth - SplitterWidth - 12f
                : viewWidth - 12f;
            float listHeight = twoColumn
                ? (_measuredListHeight > 0f
                    ? _measuredListHeight
                    : EstimateListHeight(windowSize.y))
                : Mathf.Max(200f, windowSize.y * 0.45f);

            // ウィンドウに収まる件数へ表示数を合わせる。
            // BOOTHLMリスト内表示では「戻る」ボタンが一覧スクロールビューの
            // 中にあるため、その分をグリッドの高さから差し引く
            bool inBoothList = _paginationViewModel.SelectedTab == 4
                && _assetBrowserViewModel.CurrentList != null;
            float gridHeight = inBoothList
                ? Mathf.Max(120f, listHeight - _measuredBackButtonHeight)
                : listHeight;
            UpdateItemsPerPage(leftWidth, gridHeight);
            _paginationViewModel.ClampPageToItemCount(totalItems.Count);

            PreparePageItems(totalItems);
            EnsureSelection();

            if (twoColumn)
            {
                EditorGUILayout.BeginHorizontal(GUILayout.ExpandHeight(true));
                DrawListColumn(leftWidth, expandHeight: true, fixedHeight: 0f);
                DrawSplitter(viewWidth);
                DrawDetailColumn(rightWidth, expandHeight: true, fixedHeight: 0f);
                EditorGUILayout.EndHorizontal();
            }
            else
            {
                // 狭幅では縦積み（一覧を上、詳細を下）
                EditorGUILayout.BeginVertical(GUILayout.ExpandHeight(true));
                DrawListColumn(leftWidth, expandHeight: false, fixedHeight: listHeight);
                DrawDetailColumn(leftWidth, expandHeight: true, fixedHeight: 0f);
                EditorGUILayout.EndVertical();
            }

            _paginationView.DrawPaginationButtons(totalItems.Count);
        }

        /// <summary>
        /// 詳細カラム幅（保存済みのドラッグ結果、無ければ従来の割合計算）
        /// 左カラムの最小幅を割らない範囲にクランプする
        /// </summary>
        private float GetDetailColumnWidth(float viewWidth)
        {
            _detailColumnWidth ??= EditorPrefs.HasKey(PREFS_KEY_DETAIL_WIDTH)
                ? EditorPrefs.GetFloat(PREFS_KEY_DETAIL_WIDTH)
                : Mathf.Clamp(viewWidth * 0.36f, 300f, 460f);
            float maxRight = Mathf.Min(
                MaxRightColumnWidth,
                viewWidth - MinLeftColumnWidth - SplitterWidth - 12f);
            return Mathf.Clamp(_detailColumnWidth.Value, MinRightColumnWidth, Mathf.Max(MinRightColumnWidth, maxRight));
        }

        /// <summary>
        /// カラム区切りのドラッグハンドル
        /// </summary>
        private void DrawSplitter(float viewWidth)
        {
            Rect rect = GUILayoutUtility.GetRect(
                SplitterWidth, 0f,
                GUILayout.Width(SplitterWidth), GUILayout.ExpandHeight(true));
            EditorGUIUtility.AddCursorRect(rect, MouseCursor.ResizeHorizontal);

            if (Event.current.type == EventType.Repaint)
            {
                Color line = EditorGUIUtility.isProSkin
                    ? new Color(0f, 0f, 0f, 0.45f)
                    : new Color(0f, 0f, 0f, 0.2f);
                EditorGUI.DrawRect(
                    new Rect(rect.x + (rect.width - 1f) / 2f, rect.y, 1f, rect.height), line);
            }

            int controlId = GUIUtility.GetControlID("UniAssetSplitter".GetHashCode(), FocusType.Passive);
            switch (Event.current.type)
            {
                case EventType.MouseDown:
                    if (Event.current.button == 0 && rect.Contains(Event.current.mousePosition))
                    {
                        _draggingSplitter = true;
                        _splitterDragStartX = Event.current.mousePosition.x;
                        _splitterDragStartWidth = GetDetailColumnWidth(viewWidth);
                        GUIUtility.hotControl = controlId;
                        Event.current.Use();
                    }
                    break;
                case EventType.MouseDrag:
                    if (_draggingSplitter && GUIUtility.hotControl == controlId)
                    {
                        float maxRight = Mathf.Min(
                            MaxRightColumnWidth,
                            viewWidth - MinLeftColumnWidth - SplitterWidth - 12f);
                        _detailColumnWidth = Mathf.Clamp(
                            _splitterDragStartWidth - (Event.current.mousePosition.x - _splitterDragStartX),
                            MinRightColumnWidth,
                            Mathf.Max(MinRightColumnWidth, maxRight));
                        Event.current.Use();
                        if (EditorWindow.focusedWindow != null) EditorWindow.focusedWindow.Repaint();
                    }
                    break;
                case EventType.MouseUp:
                    if (_draggingSplitter && GUIUtility.hotControl == controlId)
                    {
                        _draggingSplitter = false;
                        GUIUtility.hotControl = 0;
                        if (_detailColumnWidth.HasValue)
                        {
                            EditorPrefs.SetFloat(PREFS_KEY_DETAIL_WIDTH, _detailColumnWidth.Value);
                        }
                        Event.current.Use();
                    }
                    break;
            }
        }

        /// <summary>
        /// 一覧カラムに使える高さの見積もり
        /// （ウィンドウ高さ − 実測ヘッダー − ページネーションバー − 余白）
        /// </summary>
        private float EstimateListHeight(float windowHeight)
        {
            float header = _headerBottom > 0f ? _headerBottom : 96f;
            // ページネーションボタン1段分（実寸に近い値。余分に引くと
            // 境界付近で1行分を失うため、見積もりは控えめにする）
            const float paginationHeight = 24f;
            float height = windowHeight - header - paginationHeight - 4f;
            // 「戻る」ボタン分は呼び出し側で差し引く（実測値を使うため）
            return Mathf.Max(120f, height);
        }

        /// <summary>
        /// 列数と実カード幅を決める。余りを右に空白として残さず、
        /// カード幅へ均等に配分して一覧幅いっぱいに広げる。
        /// あと少しで1列増やせる場合は、カード幅を少し詰めて増やす。
        /// どちらも実カード幅がアイテムサイズ設定に近い方を選ぶ
        /// （空白ゼロを保ちつつ、設定値からのずれを最小にするため）。
        /// ずれが上限を超える場合は無理に合わせず、空白が残る方を選ぶ
        /// </summary>
        private static int ComputeGridColumns(float availableWidth, float itemSize, out float cardWidth)
        {
            // 一覧幅自体がカード1枚分に満たない場合は、はみ出させず幅に合わせる
            if (availableWidth <= itemSize)
            {
                cardWidth = Mathf.Max(1f, availableWidth);
                return 1;
            }

            int columns = Mathf.Max(1,
                Mathf.FloorToInt((availableWidth + GridSpacing) / (itemSize + GridSpacing)));
            float maxDeviation = Mathf.Min(
                MaxCardWidthDeviation, itemSize * MaxCardWidthDeviationRatio);

            // 現在の列数のまま余りを配分した場合の幅（設定値以上になる）
            float widenedWidth = FillWidth(availableWidth, columns);
            // 1列増やして余りを配分した場合の幅（設定値未満になる）
            float squeezedWidth = FillWidth(availableWidth, columns + 1);
            bool widenedOk = widenedWidth - itemSize <= maxDeviation;
            bool squeezedOk = itemSize - squeezedWidth <= maxDeviation;

            if (squeezedOk && (!widenedOk
                || itemSize - squeezedWidth <= widenedWidth - itemSize))
            {
                cardWidth = squeezedWidth;
                return columns + 1;
            }

            // 広げ幅が上限を超える場合は上限で止める（空白が残るが、
            // カードが極端に横長になるよりましなため）
            cardWidth = widenedOk ? widenedWidth : itemSize + maxDeviation;
            return columns;
        }

        /// <summary>
        /// 指定列数で一覧幅いっぱいに広げた場合のカード幅
        /// </summary>
        private static float FillWidth(float availableWidth, int columns)
        {
            return (availableWidth - GridSpacing * (columns - 1)) / columns;
        }

        /// <summary>
        /// 一覧カラムの実寸とアイテムサイズから列数×行数を計算し、
        /// 1ページの表示数をスクロールなしで収まる件数に合わせる
        /// </summary>
        private void UpdateItemsPerPage(float leftWidth, float listHeight)
        {
            float itemSize = GUIStyleManager.ItemSize;
            // スクロールバー分は常時差し引く（表示有無で幅が変わって振動しないように）
            float availableWidth = leftWidth - 24f;
            int columns = ComputeGridColumns(availableWidth, itemSize, out float cardWidth);
            _gridColumns = columns;
            _effectiveCardWidth = cardWidth;
            // カード高さは DrawItemCard の計算と同じ（サムネ + タイトル2行 + 作者1行 + 余白）。
            // サムネ高さはカード幅に連動するため、設定値ではなく実カード幅から求める
            float cardHeight = cardWidth + 4f + EditorGUIUtility.singleLineHeight * 3f;
            int rows = ComputeFittedRows(
                listHeight, cardHeight, GridSpacing, MaxCardSqueeze,
                EditorGUIUtility.singleLineHeight * 4f, out float fittedCardHeight);
            _effectiveCardHeight = fittedCardHeight;

            int itemsPerPage = Mathf.Clamp(columns * rows, MinItemsPerPage, MaxItemsPerPage);
            ApplyItemsPerPage(itemsPerPage, contextKind: 0);
        }

        /// <summary>
        /// 高さ方向の行数と実高さを決める（アイテムグリッドと
        /// BOOTHLMリスト選択画面で共通）。
        /// 余りは行の高さへ均等に配分して空白を残さず、あと少しで
        /// 1行増やせる場合は少し詰めて増やす。どちらも標準高さからの
        /// ずれが小さい方を選ぶ。ずれが上限を超える場合は無理に
        /// 合わせず、上限で止めて空白を残す
        /// （サムネや行が潰れて見えるより空白の方がましなため）
        /// </summary>
        private static int ComputeFittedRows(
            float availableHeight, float standardHeight, float spacing,
            float maxDeviation, float minHeight, out float effectiveHeight)
        {
            if (availableHeight <= standardHeight)
            {
                effectiveHeight = Mathf.Max(1f, availableHeight);
                return 1;
            }

            int rows = Mathf.Max(1,
                Mathf.FloorToInt((availableHeight + spacing) / (standardHeight + spacing)));
            // 現在の行数のまま余りを配分した場合の高さ（標準以上になる）
            float widenedHeight = (availableHeight - spacing * (rows - 1)) / rows;
            // 1行増やして余りを配分した場合の高さ（標準未満になる）
            float squeezedHeight = (availableHeight - spacing * rows) / (rows + 1);
            bool widenedOk = widenedHeight - standardHeight <= maxDeviation;
            bool squeezedOk = standardHeight - squeezedHeight <= maxDeviation
                && squeezedHeight > minHeight;

            if (squeezedOk && (!widenedOk
                || standardHeight - squeezedHeight <= widenedHeight - standardHeight))
            {
                effectiveHeight = squeezedHeight;
                return rows + 1;
            }

            effectiveHeight = widenedOk ? widenedHeight : standardHeight + maxDeviation;
            return rows;
        }

        /// <summary>
        /// BOOTHLMリスト選択画面（1行100pxの行リスト）の表示数を、
        /// ウィンドウに収まる行数に合わせる。カードグリッドではないため
        /// 列はなく、行の高さの配分・詰めで空白を消す
        /// </summary>
        private void UpdateListSelectionItemsPerPage(float listHeight)
        {
            // ボタンスタイルの上下マージンも行ピッチに含める
            // （含めないと行数分だけはみ出してスクロールが出るため）
            float rowSpacing = GridSpacing + GUIStyleManager.Button.margin.vertical;
            int rows = ComputeFittedRows(
                listHeight, ListRowHeight, rowSpacing, MaxCardSqueeze,
                ListRowHeight - MaxCardSqueeze - 1f, out float rowHeight);
            _effectiveListRowHeight = rowHeight;

            int itemsPerPage = Mathf.Clamp(rows, MinItemsPerPage, MaxItemsPerPage);
            ApplyItemsPerPage(itemsPerPage, contextKind: 1);
        }

        /// <summary>
        /// 計算した表示数を反映する。同一画面内での変化（リサイズ等）では
        /// 今表示中の先頭アイテムが含まれるページへ寄せて位置を保つ。
        /// 画面が切り替わった直後はページ番号をそのまま使う
        /// （状態復元したページを旧画面の表示数で換算しないため）
        /// </summary>
        private void ApplyItemsPerPage(int itemsPerPage, int contextKind)
        {
            int tab = _paginationViewModel.SelectedTab;
            var list = contextKind == 0 ? _assetBrowserViewModel.CurrentList : null;
            int listId = list?.Id ?? -1;
            int listType = list != null ? (int)list.Type : -1;
            bool sameContext = contextKind == _dynamicPageContextKind
                && tab == _dynamicPageContextTab
                && listId == _dynamicPageContextListId
                && listType == _dynamicPageContextListType;

            if (!sameContext)
            {
                _dynamicPageContextKind = contextKind;
                _dynamicPageContextTab = tab;
                _dynamicPageContextListId = listId;
                _dynamicPageContextListType = listType;
                _paginationViewModel.ItemsPerPage = itemsPerPage;
                _appliedItemsPerPage = itemsPerPage;
                return;
            }

            if (itemsPerPage == _appliedItemsPerPage) return;

            int firstIndex = _paginationViewModel.CurrentPage * _appliedItemsPerPage;
            _paginationViewModel.ItemsPerPage = itemsPerPage;
            _appliedItemsPerPage = itemsPerPage;
            _paginationViewModel.RestorePage(firstIndex / itemsPerPage);
            _scrollPosition = Vector2.zero;
        }

        /// <summary>
        /// スクロールビューの実寸を記録し、次フレームの行数計算に使う
        /// （見積もりとの差で境界付近の1行を失わないため）
        /// BeginScrollView 直後はグループ開始直後で GetLastRect が
        /// エラーになるため、必ず EndScrollView の後に呼ぶこと
        /// （親グループ内でのスクロールビュー自体の矩形が取れる）
        /// </summary>
        private void MeasureScrollViewHeight(ref float measuredHeight)
        {
            if (Event.current.type != EventType.Repaint) return;
            float measured = GUILayoutUtility.GetLastRect().height;
            if (measured > 0f && Mathf.Abs(measured - measuredHeight) > 1f)
            {
                measuredHeight = measured;
                if (EditorWindow.focusedWindow != null) EditorWindow.focusedWindow.Repaint();
            }
        }

        /// <summary>
        /// 一覧カラムの描画（カードグリッド）
        /// </summary>
        private void DrawListColumn(float columnWidth, bool expandHeight, float fixedHeight)
        {
            var options = expandHeight
                ? new[] { GUILayout.Width(columnWidth), GUILayout.ExpandHeight(true) }
                : new[] { GUILayout.Width(columnWidth), GUILayout.Height(fixedHeight) };
            _scrollPosition = EditorGUILayout.BeginScrollView(_scrollPosition, options);

            if (_paginationViewModel.SelectedTab == 4 && _assetBrowserViewModel.CurrentList != null)
            {
                bool backClicked = GUILayout.Button("← " + LocalizationService.Instance.GetString("list_back"), GUIStyleManager.Button, GUILayout.Width(150));
                // 「戻る」ボタン＋下の余白の実寸を記録し、グリッド高さから引く
                if (Event.current.type == EventType.Repaint)
                {
                    float measured = GUILayoutUtility.GetLastRect().height
                        + GUIStyleManager.Button.margin.vertical + 5f;
                    if (measured > 5f && Mathf.Abs(measured - _measuredBackButtonHeight) > 1f)
                    {
                        _measuredBackButtonHeight = measured;
                        if (EditorWindow.focusedWindow != null) EditorWindow.focusedWindow.Repaint();
                    }
                }
                if (backClicked)
                {
                    _assetBrowserViewModel.CurrentList = null;
                    _paginationViewModel.ResetPage();
                    _searchViewModel.ClearSearchCriteria(); // クエリをクリアして全リスト表示に戻す（オプション）
                    _searchView.ResetInputBuffers();
                    _cachedItems = null;
                    _selectedItem = null;
                    if (EditorWindow.focusedWindow != null) EditorWindow.focusedWindow.Repaint();
                    EditorGUILayout.EndScrollView();
                    return;
                }
                EditorGUILayout.Space(5);
            }

            DrawItemGrid(columnWidth);
            EditorGUILayout.EndScrollView();

            if (expandHeight)
            {
                MeasureScrollViewHeight(ref _measuredListHeight);
            }
        }

        /// <summary>
        /// カードグリッドの描画（列数はカラム幅とアイテムサイズから計算）
        /// </summary>
        private void DrawItemGrid(float columnWidth)
        {
            float spacing = GridSpacing;
            // 列数と実カード幅は表示数計算（UpdateItemsPerPage）と同じ値を使う。
            // 描画側で別に計算すると表示数と列数がずれるため。
            // サムネ・タイトル・選択ハイライト・D&D判定はすべて
            // DrawItemCard に渡す実カード幅に追随する
            int columns = _gridColumns;
            float cardWidth = _effectiveCardWidth;
            if (cardWidth <= 0f)
            {
                columns = ComputeGridColumns(
                    columnWidth - 24f, GUIStyleManager.ItemSize, out cardWidth);
            }

            for (int rowStart = 0; rowStart < _cachedPageItems.Count; rowStart += columns)
            {
                EditorGUILayout.BeginHorizontal();
                int rowEnd = Mathf.Min(rowStart + columns, _cachedPageItems.Count);
                for (int i = rowStart; i < rowEnd; i++)
                {
                    var item = _cachedPageItems[i];
                    if (_assetItemView.DrawItemCard(item, cardWidth, ReferenceEquals(item, _selectedItem), _effectiveCardHeight))
                    {
                        _selectedItem = item;
                        _detailScrollPosition = Vector2.zero;
                    }
                    if (i < rowEnd - 1)
                    {
                        GUILayout.Space(spacing);
                    }
                }
                GUILayout.FlexibleSpace();
                EditorGUILayout.EndHorizontal();
                // 行間は行の間だけ（末尾に入れると行数計算とずれて
                // 最下行の下に余分なスクロール余白が出るため）
                if (rowEnd < _cachedPageItems.Count)
                {
                    EditorGUILayout.Space(spacing);
                }
            }
        }

        /// <summary>
        /// 詳細カラムの描画
        /// </summary>
        private void DrawDetailColumn(float columnWidth, bool expandHeight, float fixedHeight)
        {
            var options = expandHeight
                ? new[] { GUILayout.Width(columnWidth), GUILayout.ExpandHeight(true) }
                : new[] { GUILayout.Width(columnWidth), GUILayout.Height(fixedHeight) };
            _detailScrollPosition = EditorGUILayout.BeginScrollView(_detailScrollPosition, options);

            if (_selectedItem != null)
            {
                _assetItemView.ShowItemDetail(_selectedItem, columnWidth - 24f);
            }
            else
            {
                EditorGUILayout.HelpBox(
                    LocalizationService.Instance.GetString("select_item"),
                    MessageType.Info);
            }

            EditorGUILayout.EndScrollView();
        }

        /// <summary>
        /// 選択中アイテムが現在ページに無ければ先頭を選択する
        /// （検索・ページ・タブ変更時の選択リセットを兼ねる）
        /// </summary>
        private void EnsureSelection()
        {
            if (_selectedItem != null && _cachedPageItems.Contains(_selectedItem))
            {
                return;
            }
            _selectedItem = _cachedPageItems.Count > 0 ? _cachedPageItems[0] : null;
            _detailScrollPosition = Vector2.zero;
        }

        private List<BOOTHLMList> GetFilteredLists()
        {
            var lists = DatabaseService.GetBOOTHLMLists();
            string filterText = _searchViewModel.SearchCriteria.SearchQuery;
            return string.IsNullOrEmpty(filterText)
                ? lists
                : lists.Where(l => l.Title.Contains(filterText, System.StringComparison.OrdinalIgnoreCase)).ToList();
        }

        private void DrawListSelectionView(List<BOOTHLMList> filteredLists)
        {
            if (filteredLists.Count == 0)
            {
                EditorGUILayout.HelpBox("No lists found.", MessageType.Info);
                return;
            }

            // ウィンドウに収まる行数だけを1ページとして表示する
            int startIndex = _paginationViewModel.CurrentPage * _paginationViewModel.ItemsPerPage;
            int endIndex = Mathf.Min(startIndex + _paginationViewModel.ItemsPerPage, filteredLists.Count);
            for (int i = startIndex; i < endIndex; i++)
            {
                if (i > startIndex)
                {
                    EditorGUILayout.Space(GridSpacing);
                }
                DrawListSelectionButton(filteredLists[i]);
            }
        }

        private void DrawListSelectionButton(BOOTHLMList list)
        {
            // ボタンの矩形領域を確保（標準100px、余り配分・詰めで前後する）
            Rect rect = GUILayoutUtility.GetRect(0, _effectiveListRowHeight, GUIStyleManager.Button, GUILayout.ExpandWidth(true));
            
            // クリック判定
            if (GUI.Button(rect, "", GUIStyleManager.Button))
            {
                _assetBrowserViewModel.CurrentList = list;
                _paginationViewModel.ResetPage();
                _searchViewModel.ClearSearchCriteria();
                _searchView.ResetInputBuffers();
                _cachedItems = null;
                if (EditorWindow.focusedWindow != null) EditorWindow.focusedWindow.Repaint();
            }

            // コンテンツの描画位置
            // 行を詰めた場合はサムネも行高に合わせて小さくする
            float iconSize = Mathf.Min(80f, Mathf.Max(32f, rect.height - 20f));
            float padding = 10;
            float startX = rect.x + padding;
            float centerY = rect.y + (rect.height - iconSize) / 2;
            
            // プレビューアイテムを取得してサムネイルを描画
            var result = _assetBrowserViewModel.GetListPreviewItems(list);
            var totalCount = result.TotalCount;
            var previewItems = result.Items;
            
            // 描画設定
            int maxStack = 5;
            float overlapOffset = 20f;
            float totalStackWidth = iconSize + (Mathf.Min(previewItems.Count, maxStack) - 1) * overlapOffset;
            if (previewItems.Count <= 1) totalStackWidth = iconSize;
            
            // アイコン領域の幅 (最大幅)
            float fixedIconAreaWidth = iconSize + (maxStack - 1) * overlapOffset; // 80 + 4 * 20 = 160
            
            // 中央寄せのための開始X座標計算
            float currentStacksStartX = startX + (fixedIconAreaWidth - totalStackWidth) / 2;

            int drawCount = Mathf.Min(previewItems.Count, maxStack);
            
            // 左(i=0)が手前、右に行くにつれ奥(i=4)
            // 奥のもの(indexが大きいもの)から描画する
            for (int i = drawCount - 1; i >= 0; i--)
            {
                var item = previewItems[i];
                var tex = ImageServices.Instance.LoadTexture(item.GetImagePath());
                
                // 左(0)から右(4)へずらす
                float xOffset = i * overlapOffset;
                
                Rect iconRect = new Rect(currentStacksStartX + xOffset, centerY, iconSize, iconSize);
                
                if (tex != null)
                {
                    GUI.DrawTexture(iconRect, tex, ScaleMode.ScaleToFit);
                }
                else
                {
                    // No Image placeholder
                    GUI.Box(iconRect, "No Image", GUIStyleManager.BoxStyle);
                }
            }

            // タイトルと情報の表示
            float textStartX = startX + fixedIconAreaWidth + 20;

            string displayName = list.Title;
            if (list.Type == BOOTHLMListType.Smart) displayName += " [Smart]";
            
            Rect titleRect = new Rect(textStartX, rect.y + 10, rect.xMax - textStartX - padding, 30);
            GUI.Label(titleRect, displayName, GUIStyleManager.BoldLabel);
            
            // リストの右端にアイテム数を表示
            string countText = $"{totalCount} items";
            Vector2 countSize = GUIStyleManager.Label.CalcSize(new GUIContent(countText));
            Rect countRect = new Rect(rect.xMax - countSize.x - padding - 5, rect.y + (rect.height - countSize.y) / 2, countSize.x, countSize.y);
            GUI.Label(countRect, countText, GUIStyleManager.Label);
            
            Rect infoRect = new Rect(textStartX, rect.y + 40, countRect.x - textStartX - 20, 20);
            GUI.Label(infoRect, list.Description, GUIStyleManager.Label);
            
            // マウスオーバー時のハイライト等はGUI.Buttonがやってくれる
        }

        /// <summary>
        /// 現在ページのアイテムを用意する（ページ単位キャッシュ＋表示分のみ画像読み込み）
        /// </summary>
        private void PreparePageItems(List<IDatabaseItem> totalItems)
        {
            if (!ReferenceEquals(_pageSource, totalItems) ||
                _cachedPage != _paginationViewModel.CurrentPage ||
                _cachedItemsPerPage != _paginationViewModel.ItemsPerPage)
            {
                _pageSource = totalItems;
                _cachedPage = _paginationViewModel.CurrentPage;
                _cachedItemsPerPage = _paginationViewModel.ItemsPerPage;
                _cachedPageItems = _paginationViewModel.GetCurrentPageItems(totalItems).ToList();
                ImageServices.Instance.UpdateVisibleImages(_cachedPageItems);
            }
        }

        /// <summary>
        /// アイテムキャッシュの再計算が必要かどうか
        /// 検索条件（参照＋Version）、タブ、ソート、データベース世代、
        /// カテゴリ設定世代、選択中リストのいずれかが変わったら再計算する
        /// </summary>
        private bool IsItemCacheDirty()
        {
            if (_cachedItems == null) return true;
            var criteria = _searchViewModel.SearchCriteria;
            return !ReferenceEquals(_cachedCriteria, criteria)
                || _cachedCriteriaVersion != criteria.Version
                || _cachedTab != _paginationViewModel.SelectedTab
                || _cachedSortMethod != _assetBrowserViewModel.CurrentSortMethod
                || _cachedDatabaseGeneration != _assetBrowserViewModel.DatabaseGeneration
                || _cachedCategoryGeneration != _assetBrowserViewModel.CategoryGeneration
                || !ReferenceEquals(_cachedList, _assetBrowserViewModel.CurrentList);
        }

        private void RememberItemCacheKey()
        {
            var criteria = _searchViewModel.SearchCriteria;
            _cachedCriteria = criteria;
            _cachedCriteriaVersion = criteria.Version;
            _cachedTab = _paginationViewModel.SelectedTab;
            _cachedSortMethod = _assetBrowserViewModel.CurrentSortMethod;
            _cachedDatabaseGeneration = _assetBrowserViewModel.DatabaseGeneration;
            _cachedCategoryGeneration = _assetBrowserViewModel.CategoryGeneration;
            _cachedList = _assetBrowserViewModel.CurrentList;
        }

        private void InvalidatePageCache()
        {
            _pageSource = null;
            _cachedPage = -1;
        }
    }
}
