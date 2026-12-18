// Copyright (c) 2025-2026 sakurayuki

#nullable enable

using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditorAssetBrowser.Models;
using UnityEngine;

namespace UnityEditorAssetBrowser.Services
{
    /// <summary>
    /// タブごとの検索条件の保存用データ
    /// </summary>
    [Serializable]
    public class TabSearchState
    {
        public int tab;
        public string searchQuery = "";
        public bool showAdvancedSearch;
        public string titleSearch = "";
        public string authorSearch = "";
        public string categorySearch = "";
        public string supportedAvatarsSearch = "";
        public string tagsSearch = "";
        public string memoSearch = "";
        public bool showAvatars = true;
        public bool showWearables = true;
        public bool showWorldObjects = true;
        public bool showOtherAssets = true;
    }

    /// <summary>
    /// ウィンドウの表示状態の保存用データ
    /// </summary>
    [Serializable]
    public class UiState
    {
        public int selectedTab;
        public int currentPage;
        public float scrollX;
        public float scrollY;
        public bool hasCurrentList;
        public int currentListId = -1;
        public int currentListType = -1;
        public List<TabSearchState> tabs = new List<TabSearchState>();
        public List<string> openMemoFoldouts = new List<string>();
        public List<string> openPackageFoldouts = new List<string>();
    }

    /// <summary>
    /// 表示状態を SessionState へ保存・復元する
    /// SessionState はドメインリロード（スクリプトを含むパッケージの
    /// インポート等）を跨いで残り、エディタ再起動で消える
    /// </summary>
    public static class UiStateStore
    {
        private const string SessionKey = "UnityEditorAssetBrowser_UiState";

        public static UiState Capture(
            int selectedTab,
            int currentPage,
            Vector2 scrollPosition,
            BOOTHLMList? currentList,
            Dictionary<int, SearchCriteria> criteriaByTab,
            List<string> openMemoFoldouts,
            List<string> openPackageFoldouts)
        {
            var state = new UiState
            {
                selectedTab = selectedTab,
                currentPage = currentPage,
                scrollX = scrollPosition.x,
                scrollY = scrollPosition.y,
                hasCurrentList = currentList != null,
                currentListId = currentList?.Id ?? -1,
                currentListType = currentList != null ? (int)currentList.Type : -1,
                openMemoFoldouts = openMemoFoldouts,
                openPackageFoldouts = openPackageFoldouts,
            };

            foreach (var pair in criteriaByTab)
            {
                var criteria = pair.Value;
                state.tabs.Add(new TabSearchState
                {
                    tab = pair.Key,
                    searchQuery = criteria.SearchQuery,
                    showAdvancedSearch = criteria.ShowAdvancedSearch,
                    titleSearch = criteria.TitleSearch,
                    authorSearch = criteria.AuthorSearch,
                    categorySearch = criteria.CategorySearch,
                    supportedAvatarsSearch = criteria.SupportedAvatarsSearch,
                    tagsSearch = criteria.TagsSearch,
                    memoSearch = criteria.MemoSearch,
                    showAvatars = criteria.ShowAvatars,
                    showWearables = criteria.ShowWearables,
                    showWorldObjects = criteria.ShowWorldObjects,
                    showOtherAssets = criteria.ShowOtherAssets,
                });
            }

            return state;
        }

        public static void Save(UiState state)
        {
            SessionState.SetString(SessionKey, JsonUtility.ToJson(state));
        }

        public static UiState? Load()
        {
            string json = SessionState.GetString(SessionKey, "");
            if (string.IsNullOrEmpty(json)) return null;

            try
            {
                return JsonUtility.FromJson<UiState>(json);
            }
            catch (Exception)
            {
                // 壊れた保存データでウィンドウが開けなくならないようにする
                return null;
            }
        }

        /// <summary>
        /// 保存データからタブごとの検索条件を復元する
        /// </summary>
        public static Dictionary<int, SearchCriteria> ToCriteriaDictionary(UiState state)
        {
            var result = new Dictionary<int, SearchCriteria>();
            if (state.tabs == null) return result;

            foreach (var tabState in state.tabs)
            {
                if (tabState == null) continue;
                result[tabState.tab] = new SearchCriteria
                {
                    SearchQuery = tabState.searchQuery ?? "",
                    ShowAdvancedSearch = tabState.showAdvancedSearch,
                    TitleSearch = tabState.titleSearch ?? "",
                    AuthorSearch = tabState.authorSearch ?? "",
                    CategorySearch = tabState.categorySearch ?? "",
                    SupportedAvatarsSearch = tabState.supportedAvatarsSearch ?? "",
                    TagsSearch = tabState.tagsSearch ?? "",
                    MemoSearch = tabState.memoSearch ?? "",
                    ShowAvatars = tabState.showAvatars,
                    ShowWearables = tabState.showWearables,
                    ShowWorldObjects = tabState.showWorldObjects,
                    ShowOtherAssets = tabState.showOtherAssets,
                };
            }

            return result;
        }
    }
}
