// Copyright (c) 2025-2026 sakurayuki

#nullable enable

using UnityEditorAssetBrowser.Helper;
using UnityEditorAssetBrowser.ViewModels;
using UnityEditorAssetBrowser.Services;
using UnityEngine;

namespace UnityEditorAssetBrowser.Views
{
    /// <summary>
    /// ページネーションの表示を管理するビュー
    /// 前へ/次へボタンと現在のページ情報を表示する
    /// </summary>
    public class PaginationView
    {
        /// <summary>ページネーションのViewModel</summary>
        private readonly PaginationViewModel _paginationViewModel;

        /// <summary>
        /// コンストラクタ
        /// </summary>
        /// <param name="paginationViewModel">ページネーションのViewModel</param>
        public PaginationView(
            PaginationViewModel paginationViewModel
        )
        {
            _paginationViewModel = paginationViewModel;
        }

        /// <summary>
        /// ページネーションボタンの描画
        /// 前へ/次へボタンと現在のページ情報を表示する
        /// </summary>
        /// <param name="totalItemCount">表示中リストの総アイテム数（呼び出し側のキャッシュ済み件数）</param>
        public void DrawPaginationButtons(int totalItemCount)
        {
            GUILayout.BeginHorizontal();
            GUILayout.FlexibleSpace();
            DrawPreviousButton();
            DrawPageInfo(totalItemCount);
            DrawNextButton(totalItemCount);
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
        }

        /// <summary>
        /// 前へボタンの描画
        /// </summary>
        private void DrawPreviousButton()
        {
            if (GUILayout.Button(LocalizationService.Instance.GetString("prev_page"), GUIStyleManager.Button, GUILayout.Width(100)))
            {
                DebugLogger.Log("Previous page button clicked");
                _paginationViewModel.MoveToPreviousPage();
            }
        }

        /// <summary>
        /// ページ情報の描画
        /// </summary>
        private void DrawPageInfo(int totalItemCount)
        {
            int totalPages = _paginationViewModel.GetTotalPages(totalItemCount);
            var pageInfo = string.Format(LocalizationService.Instance.GetString("page_info_format"), _paginationViewModel.CurrentPage + 1, totalPages);
            float pageInfoWidth = GUIStyleManager.Label.CalcSize(new GUIContent(pageInfo)).x + 10f;
            GUILayout.Label(pageInfo, GUIStyleManager.Label, GUILayout.Width(pageInfoWidth));
        }

        /// <summary>
        /// 次へボタンの描画
        /// </summary>
        private void DrawNextButton(int totalItemCount)
        {
            if (GUILayout.Button(LocalizationService.Instance.GetString("next_page"), GUIStyleManager.Button, GUILayout.Width(100)))
            {
                DebugLogger.Log("Next page button clicked");
                int totalPages = _paginationViewModel.GetTotalPages(totalItemCount);
                _paginationViewModel.MoveToNextPage(totalPages);
            }
        }
    }
}
