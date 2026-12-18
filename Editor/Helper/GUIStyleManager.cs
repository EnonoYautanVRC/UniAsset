// Copyright (c) 2025-2026 sakurayuki

#nullable enable

using UnityEditor;
using UnityEngine;

namespace UnityEditorAssetBrowser.Helper
{
    /// <summary>
    /// Unity EditorのGUIスタイルを管理するクラス
    /// 共通で使用するスタイルをキャッシュし、効率的に提供する
    /// </summary>
    public static class GUIStyleManager
    {
        private const string PREFS_KEY_ICON_SIZE = "UnityEditorAssetBrowser_IconSize";
        private const string PREFS_KEY_FONT_SIZE = "UnityEditorAssetBrowser_FontSize";
        private const string PREFS_KEY_ITEM_SIZE = "UnityEditorAssetBrowser_ItemSize";

        private static int _currentFontSize = -1;
        private static int? _cachedIconSize;
        private static int? _cachedFontSize;
        private static int? _cachedItemSize;
        
        private static GUIStyle? _titleStyle;
        private static GUIStyle? _boxStyle;
        private static GUIStyle? _labelStyle;
        private static GUIStyle? _ellipsisLabelStyle;
        private static GUIStyle? _boldLabelStyle;
        private static GUIStyle? _wordWrappedLabelStyle;
        private static GUIStyle? _boldWordWrappedLabelStyle;
        private static GUIStyle? _buttonStyle;
        private static GUIStyle? _iconButtonStyle;
        private static GUIStyle? _largeButtonStyle;
        private static GUIStyle? _textFieldStyle;
        private static GUIStyle? _popupStyle;
        private static GUIStyle? _foldoutStyle;
        private static GUIStyle? _tabButtonStyle;

        /// <summary>
        /// 現在設定されているアイコンサイズ
        /// </summary>
        public static int IconSize => _cachedIconSize ??= EditorPrefs.GetInt(PREFS_KEY_ICON_SIZE, 120);

        /// <summary>一覧カード（1アイテム）の既定幅</summary>
        public const int DefaultItemSize = 140;

        /// <summary>一覧カード（1アイテム）の幅の下限</summary>
        public const int MinItemSize = 80;

        /// <summary>一覧カード（1アイテム）の幅の上限</summary>
        public const int MaxItemSize = 240;

        /// <summary>
        /// 一覧カード（1アイテム）の幅（設定の表示サイズで変更可能）
        /// </summary>
        public static int ItemSize =>
            _cachedItemSize ??= Mathf.Clamp(
                EditorPrefs.GetInt(PREFS_KEY_ITEM_SIZE, DefaultItemSize),
                MinItemSize,
                MaxItemSize);

        /// <summary>
        /// 現在設定されているフォントサイズ
        /// </summary>
        public static int FontSize => _cachedFontSize ??= EditorPrefs.GetInt(PREFS_KEY_FONT_SIZE, 13);

        public static void InvalidatePreferenceCache()
        {
            _cachedIconSize = null;
            _cachedFontSize = null;
            _cachedItemSize = null;
        }

        /// <summary>
        /// スタイルが現在のフォントサイズと一致しているか確認し、必要ならリセットする
        /// </summary>
        private static void EnsureStyles()
        {
            int size = FontSize;
            if (_currentFontSize != size)
            {
                if (_currentFontSize != -1)
                {
                    DebugLogger.Log($"Font size changed from {_currentFontSize} to {size}. Rebuilding styles.");
                }
                _currentFontSize = size;
                _titleStyle = null;
                _boxStyle = null;
                _labelStyle = null;
                _ellipsisLabelStyle = null;
                _boldLabelStyle = null;
                _wordWrappedLabelStyle = null;
                _boldWordWrappedLabelStyle = null;
                _buttonStyle = null;
                _iconButtonStyle = null;
                _largeButtonStyle = null;
                _textFieldStyle = null;
                _popupStyle = null;
                _foldoutStyle = null;
                _tabButtonStyle = null;
            }
        }

        /// <summary>
        /// 通常のラベルスタイル
        /// </summary>
        public static GUIStyle Label
        {
            get
            {
                EnsureStyles();
                _labelStyle ??= new GUIStyle(EditorStyles.label)
                {
                    fontSize = _currentFontSize
                };
                return _labelStyle;
            }
        }

        /// <summary>
        /// 1行で省略表示するラベルスタイル（ファイル行用。全文はツールチップで出す）
        /// </summary>
        public static GUIStyle EllipsisLabel
        {
            get
            {
                EnsureStyles();
                _ellipsisLabelStyle ??= new GUIStyle(EditorStyles.label)
                {
                    fontSize = _currentFontSize,
                    clipping = TextClipping.Ellipsis,
                    wordWrap = false
                };
                return _ellipsisLabelStyle;
            }
        }

        /// <summary>
        /// 太字ラベルスタイル
        /// </summary>
        public static GUIStyle BoldLabel
        {
            get
            {
                EnsureStyles();
                _boldLabelStyle ??= new GUIStyle(EditorStyles.boldLabel)
                {
                    fontSize = _currentFontSize
                };
                return _boldLabelStyle;
            }
        }

        /// <summary>
        /// 折り返しラベルスタイル
        /// </summary>
        public static GUIStyle WordWrappedLabel
        {
            get
            {
                EnsureStyles();
                _wordWrappedLabelStyle ??= new GUIStyle(EditorStyles.wordWrappedLabel)
                {
                    fontSize = _currentFontSize
                };
                return _wordWrappedLabelStyle;
            }
        }

        /// <summary>
        /// 太字の折り返しラベルスタイル（詳細カラムのタイトル用）
        /// </summary>
        public static GUIStyle BoldWordWrappedLabel
        {
            get
            {
                EnsureStyles();
                _boldWordWrappedLabelStyle ??= new GUIStyle(EditorStyles.wordWrappedLabel)
                {
                    fontSize = _currentFontSize,
                    fontStyle = FontStyle.Bold
                };
                return _boldWordWrappedLabelStyle;
            }
        }

        /// <summary>
        /// ボタンスタイル
        /// </summary>
        public static GUIStyle Button
        {
            get
            {
                EnsureStyles();
                _buttonStyle ??= new GUIStyle(GUI.skin.button)
                {
                    fontSize = _currentFontSize
                };
                return _buttonStyle;
            }
        }

        /// <summary>
        /// アイコンボタンスタイル（ファイル行の操作ボタン用。
        /// アイコンが取れずテキストへフォールバックした場合も同じスタイルで描く）
        /// </summary>
        public static GUIStyle IconButton
        {
            get
            {
                EnsureStyles();
                _iconButtonStyle ??= new GUIStyle(GUI.skin.button)
                {
                    fontSize = _currentFontSize,
                    alignment = TextAnchor.MiddleCenter,
                    imagePosition = ImagePosition.ImageLeft,
                    padding = new RectOffset(3, 3, 3, 3)
                };
                return _iconButtonStyle;
            }
        }

        /// <summary>
        /// 大きいボタンスタイル
        /// </summary>
        public static GUIStyle LargeButton
        {
            get
            {
                EnsureStyles();
                _largeButtonStyle ??= new GUIStyle(GUI.skin.button)
                {
                    fontSize = _currentFontSize + 12, // かなり大きくする
                    alignment = TextAnchor.MiddleLeft,
                    padding = new RectOffset(10, 10, 10, 10)
                };
                return _largeButtonStyle;
            }
        }

        /// <summary>
        /// テキストフィールドスタイル
        /// </summary>
        public static GUIStyle TextField
        {
            get
            {
                EnsureStyles();
                _textFieldStyle ??= new GUIStyle(EditorStyles.textField)
                {
                    fontSize = _currentFontSize
                };
                return _textFieldStyle;
            }
        }

        /// <summary>
        /// ポップアップスタイル
        /// </summary>
        public static GUIStyle Popup
        {
            get
            {
                EnsureStyles();
                _popupStyle ??= new GUIStyle(EditorStyles.popup)
                {
                    fontSize = _currentFontSize
                };
                return _popupStyle;
            }
        }

        /// <summary>
        /// フォールドアウトスタイル
        /// </summary>
        public static GUIStyle Foldout
        {
            get
            {
                EnsureStyles();
                _foldoutStyle ??= new GUIStyle(EditorStyles.foldout)
                {
                    fontSize = _currentFontSize
                };
                return _foldoutStyle;
            }
        }

        /// <summary>
        /// タブバー用のボタンスタイル
        /// </summary>
        public static GUIStyle TabButton
        {
            get
            {
                EnsureStyles();
                _tabButtonStyle ??= new GUIStyle(GUI.skin.button)
                {
                    fontSize = _currentFontSize,
                    fixedHeight = _currentFontSize + 12,
                    alignment = TextAnchor.MiddleCenter
                };
                return _tabButtonStyle;
            }
        }

        /// <summary>
        /// タイトル用のスタイル
        /// 太字で設定フォントサイズ+2ptのフォントサイズを使用し、適切なマージンを設定
        /// </summary>
        public static GUIStyle TitleStyle
        {
            get
            {
                EnsureStyles();
                _titleStyle ??= new GUIStyle(EditorStyles.boldLabel)
                {
                    fontSize = _currentFontSize + 2,
                    margin = new RectOffset(4, 4, 4, 4),
                };
                
                return _titleStyle;
            }
        }

        /// <summary>
        /// ボックス用のスタイル
        /// ヘルプボックスをベースに、適切なパディングとマージンを設定
        /// </summary>
        public static GUIStyle BoxStyle
        {
            get
            {
                _boxStyle ??= new GUIStyle(EditorStyles.helpBox)
                {
                    padding = new RectOffset(10, 10, 10, 10),
                    margin = new RectOffset(0, 0, 5, 5),
                };
                
                return _boxStyle;
            }
        }
    }
}
