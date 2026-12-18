// Copyright (c) 2025-2026 sakurayuki

#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditorAssetBrowser.Models;
using UnityEditorAssetBrowser.Helper;
using UnityEditorAssetBrowser.Interfaces;
using UnityEngine;

namespace UnityEditorAssetBrowser.Services
{
    /// <summary>
    /// インポートリストを管理し、一括インポートを実行するサービス
    ///
    /// スクリプトを含むパッケージのインポートではドメインリロードが起き、
    /// static なキュー・進行状態・イベントハンドラ・delayCall が全て失われる。
    /// そのため二重に対策する:
    /// 1. バッチ実行中は LockReloadAssemblies でリロード自体を遅延し、
    ///    全件終わってから Unlock して一度だけリロードさせる。
    /// 2. それでもリロードが起きた場合の安全網として、キューと進行状態を
    ///    SessionState に保存し、リロード後に復元して続きから再開する。
    /// </summary>
    [InitializeOnLoad]
    public class ImportQueueService
    {
        private const string SessionKey = "UnityEditorAssetBrowser_ImportQueue";

        /// <summary>
        /// 現在アイテムの処理段階。リロード後の再開判断に使う。
        /// Preparing: まだ AssetDatabase.ImportPackage を呼んでいない
        ///            （更新確認・サムネイル取得・パッケージ加工中）→ 再試行してよい。
        /// Importing: ImportPackage 呼び出し済みで完了待ち
        ///            → 完了扱いにして次へ進む（再試行すると二重インポートと
        ///              「インポート→リロード→再インポート」の無限ループになるため）。
        /// </summary>
        private enum ImportPhase
        {
            Idle = 0,
            Preparing = 1,
            Importing = 2,
        }

        [Serializable]
        private class PersistedItem
        {
            public string packagePath = "";
            public string packageName = "";
            public string thumbnailPath = "";
            public string category = "";
            public int boothId;
        }

        [Serializable]
        private class PersistedState
        {
            public List<PersistedItem> items = new List<PersistedItem>();
            public bool isImporting;
            public int currentIndex;
            public int phase;
        }

        private static ImportQueueService? _instance;
        public static ImportQueueService Instance => _instance ??= new ImportQueueService();

        private readonly List<ImportQueueItem> _queue = new();
        public IReadOnlyList<ImportQueueItem> Queue => _queue;

        public event Action? OnQueueChanged;
        public event Action? OnImportStarted;
        public event Action? OnImportCompleted;
        public event Action<int, int>? OnImportProgress; // current, total

        private bool _isImporting;
        public bool IsImporting => _isImporting;

        private int _currentImportIndex;
        public int CurrentImportIndex => _currentImportIndex;

        private ImportPhase _phase = ImportPhase.Idle;
        private bool _reloadLocked;
        private bool _handlersRegistered;
        private bool _awaitingImportCompletion;
        private bool _needsResume;
        private int _activeGeneration;

        static ImportQueueService()
        {
            // ドメインリロード後、保存済みの進行中バッチがあれば再開する。
            // 通常起動時にも一度だけ走るが、進行中状態が無ければ何もしない。
            EditorApplication.delayCall += () => Instance.ResumeAfterReloadIfNeeded();
        }

        private ImportQueueService()
        {
            RestoreState();
        }

        /// <summary>
        /// キューにアイテムを追加
        /// </summary>
        public void Add(
            string packagePath,
            string packageName,
            string thumbnailPath,
            string category,
            IDatabaseItem? databaseItem = null)
        {
            if (_queue.Any(x => x.PackagePath == packagePath))
            {
                DebugLogger.Log($"Queue already contains: {packageName}");
                return;
            }

            _queue.Add(new ImportQueueItem
            {
                PackagePath = packagePath,
                PackageName = packageName,
                ThumbnailPath = thumbnailPath,
                Category = category,
                BoothId = Math.Max(0, databaseItem?.GetBoothId() ?? 0),
                DatabaseItem = databaseItem
            });
            SaveState();
            OnQueueChanged?.Invoke();
            DebugLogger.Log($"Added to import queue: {packageName}");
        }

        /// <summary>
        /// キューからアイテムを削除
        /// </summary>
        public void Remove(int index)
        {
            if (index < 0 || index >= _queue.Count) return;

            if (_isImporting)
            {
                // 処理中アイテム自体の削除は進行を壊すため受け付けない。
                // 処理済み側の削除は現在位置をずらして追従する。
                if (index == _currentImportIndex)
                {
                    DebugLogger.Log("Cannot remove the item currently being imported.");
                    return;
                }
                if (index < _currentImportIndex) _currentImportIndex--;
            }

            DebugLogger.Log($"Removing from import queue: {_queue[index].PackageName}");
            _queue.RemoveAt(index);
            SaveState();
            OnQueueChanged?.Invoke();
        }

        /// <summary>
        /// キューのアイテムを移動
        /// </summary>
        public void Move(int oldIndex, int newIndex)
        {
            if (_isImporting)
            {
                // 進行中の並び替えは現在位置との対応が崩れるため受け付けない
                DebugLogger.Log("Cannot reorder the import queue while importing.");
                return;
            }

            if (oldIndex >= 0 && oldIndex < _queue.Count && newIndex >= 0 && newIndex < _queue.Count)
            {
                var item = _queue[oldIndex];
                _queue.RemoveAt(oldIndex);
                _queue.Insert(newIndex, item);
                SaveState();
                OnQueueChanged?.Invoke();
            }
        }

        /// <summary>
        /// キューをクリア
        /// </summary>
        public void Clear()
        {
            DebugLogger.Log("Clearing import queue.");
            _queue.Clear();

            if (_needsResume)
            {
                // リロード後の再開前にクリアされた場合はバッチ自体を取り消す
                _needsResume = false;
                _isImporting = false;
                _phase = ImportPhase.Idle;
                _currentImportIndex = 0;
                UnlockReloadAssemblies();
            }

            SaveState();
            OnQueueChanged?.Invoke();
        }

        /// <summary>
        /// 一括インポートを開始
        /// </summary>
        public void StartImport()
        {
            if (_isImporting || _queue.Count == 0) return;

            DebugLogger.Log($"Starting batch import. Items: {_queue.Count}");

            _isImporting = true;
            _currentImportIndex = 0;
            _phase = ImportPhase.Preparing;

            // バッチ中はドメインリロードを遅延し、全件終わってから一度だけ
            // リロードさせる。これが無いとスクリプト入りパッケージの完了時点で
            // リロードが起き、残りのキューが消える。
            LockReloadAssemblies();
            SaveState();
            OnImportStarted?.Invoke();

            try
            {
                ProcessNextImport();
            }
            catch (Exception ex)
            {
                DebugLogger.LogError($"Batch import aborted: {ex.Message}");
                FinishImport();
            }
        }

        /// <summary>
        /// ドメインリロードで中断されたバッチを再開する
        /// </summary>
        private void ResumeAfterReloadIfNeeded()
        {
            if (!_needsResume || !_isImporting) return;
            _needsResume = false;

            DebugLogger.Log(
                $"Resuming batch import after domain reload. " +
                $"Index: {_currentImportIndex}/{_queue.Count}, Phase: {_phase}");

            if (_phase == ImportPhase.Importing)
            {
                // ImportPackage 呼び出し後にリロードしたアイテムは完了扱いにする。
                // アセット展開自体はリロード前に終わっている想定で、再試行すると
                // 二重インポートと無限ループの危険があるため。
                DebugLogger.Log("Item in flight during reload is treated as completed.");
                _currentImportIndex++;
            }

            _phase = ImportPhase.Preparing;
            _awaitingImportCompletion = false;
            LockReloadAssemblies();
            SaveState();
            OnImportStarted?.Invoke();

            try
            {
                ProcessNextImport();
            }
            catch (Exception ex)
            {
                DebugLogger.LogError($"Resumed batch import aborted: {ex.Message}");
                FinishImport();
            }
        }

        private void ProcessNextImport()
        {
            if (!_isImporting) return;

            if (_currentImportIndex >= _queue.Count)
            {
                FinishImport();
                return;
            }

            var item = _queue[_currentImportIndex];
            OnImportProgress?.Invoke(_currentImportIndex + 1, _queue.Count);

            DebugLogger.Log($"Importing ({_currentImportIndex + 1}/{_queue.Count}): {item.PackageName}");

            if (string.IsNullOrEmpty(item.PackagePath))
            {
                DebugLogger.LogWarning($"Skipping queue item with empty package path: {item.PackageName}");
                _currentImportIndex++;
                SaveState();
                EditorApplication.delayCall += ProcessNextImport;
                return;
            }

            ResolveDatabaseItem(item);

            // このアイテム用の世代番号。古いコールバックの二重発火で
            // 次のアイテムまで飛ばさないようにする。
            int generation = ++_activeGeneration;
            _awaitingImportCompletion = false;
            _phase = ImportPhase.Preparing;
            SaveState();
            RegisterHandlers();

            try
            {
                // UnityPackageServicesを使用してインポート（サムネイル生成などを含む）
                // ダイアログは強制的に非表示
                BoothUpdateCheckService.CheckBeforeImport(
                    item.DatabaseItem,
                    () => UnityPackageServices.ImportPackageAndSetThumbnails(
                        item.PackagePath,
                        item.ThumbnailPath,
                        item.Category,
                        null, // forceImportToCategoryFolder
                        false, // showDialog
                        (error) => // onPreImportError
                        {
                            DebugLogger.LogError($"Pre-import error for {item.PackageName}: {error}");
                            AdvanceFromCallback(generation);
                        },
                        () => MarkImportStarted(generation)),
                    () => AdvanceFromCallback(generation));
            }
            catch (Exception ex)
            {
                DebugLogger.LogError($"Failed to start import for {item.PackageName}: {ex.Message}");
                AdvanceFromCallback(generation);
            }
        }

        /// <summary>
        /// AssetDatabase.ImportPackage が実際に呼ばれた時点で段階を進める
        /// </summary>
        private void MarkImportStarted(int generation)
        {
            if (generation != _activeGeneration) return;
            _awaitingImportCompletion = true;
            _phase = ImportPhase.Importing;
            SaveState();
        }

        /// <summary>
        /// インポート開始前エラー／スキップ時に次へ進む
        /// </summary>
        private void AdvanceFromCallback(int generation)
        {
            if (generation != _activeGeneration) return;
            _activeGeneration++;
            _awaitingImportCompletion = false;
            UnregisterHandlers();
            _currentImportIndex++;
            _phase = ImportPhase.Preparing;
            SaveState();
            // 同期スキップが連続しても再帰が深くならないよう delayCall 経由にする。
            // 途中でリロードしても保存済みインデックスから再開できる。
            EditorApplication.delayCall += ProcessNextImport;
        }

        private void OnPackageImportCompleted(string packageName)
        {
            if (!TryConsumeCompletionEvent()) return;
            AdvanceAfterCompletionEvent();
        }

        private void OnPackageImportFailed(string packageName, string errorMessage)
        {
            if (!TryConsumeCompletionEvent()) return;
            DebugLogger.LogError($"Import failed for {packageName}: {errorMessage}");
            AdvanceAfterCompletionEvent();
        }

        private void OnPackageImportCancelled(string packageName)
        {
            if (!TryConsumeCompletionEvent()) return;
            DebugLogger.LogWarning($"Import cancelled for {packageName}");
            AdvanceAfterCompletionEvent();
        }

        /// <summary>
        /// 完了系イベントを受け付けるか判定する。
        /// ImportPackage 呼び出し前（更新確認中など）に届いたイベントは、
        /// リロード前に開始した別インポートの残りとみなして無視する。
        /// </summary>
        private bool TryConsumeCompletionEvent()
        {
            if (!_awaitingImportCompletion)
            {
                DebugLogger.Log("Ignoring import completion event with no import in flight.");
                return false;
            }

            _awaitingImportCompletion = false;
            return true;
        }

        private void AdvanceAfterCompletionEvent()
        {
            _activeGeneration++;
            UnregisterHandlers();
            _currentImportIndex++;
            _phase = ImportPhase.Preparing;
            SaveState();
            // 少し遅延させて次を実行（Unityの処理安定のため）
            EditorApplication.delayCall += ProcessNextImport;
        }

        private void RegisterHandlers()
        {
            if (_handlersRegistered) return;
            AssetDatabase.importPackageCompleted += OnPackageImportCompleted;
            AssetDatabase.importPackageFailed += OnPackageImportFailed;
            AssetDatabase.importPackageCancelled += OnPackageImportCancelled;
            _handlersRegistered = true;
        }

        private void UnregisterHandlers()
        {
            if (!_handlersRegistered) return;
            AssetDatabase.importPackageCompleted -= OnPackageImportCompleted;
            AssetDatabase.importPackageFailed -= OnPackageImportFailed;
            AssetDatabase.importPackageCancelled -= OnPackageImportCancelled;
            _handlersRegistered = false;
        }

        private void FinishImport()
        {
            _isImporting = false;
            _phase = ImportPhase.Idle;
            _awaitingImportCompletion = false;
            _needsResume = false;
            UnregisterHandlers();
            DebugLogger.Log("Batch import completed.");

            // インポート完了時にリストをクリアし、保存状態も空で上書きする
            // （古いキューがリロード後に復活しないようにする）
            _queue.Clear();
            _currentImportIndex = 0;
            SaveState();
            OnQueueChanged?.Invoke();

            OnImportCompleted?.Invoke();

            // ここで初めてリロードを許可し、遅延していたコンパイル・
            // ドメインリロードを一度だけ起こす
            UnlockReloadAssemblies();

            // インポート完了後にアセットデータベースをリフレッシュ
            AssetDatabase.Refresh();
        }

        private void LockReloadAssemblies()
        {
            if (_reloadLocked) return;
            EditorApplication.LockReloadAssemblies();
            _reloadLocked = true;
        }

        private void UnlockReloadAssemblies()
        {
            if (!_reloadLocked) return;
            _reloadLocked = false;
            EditorApplication.UnlockReloadAssemblies();
        }

        /// <summary>
        /// リロード後に失われた DatabaseItem を Booth ID から再解決する。
        /// データベース未読み込み等で解決できない場合は更新確認だけを
        /// スキップし、インポート自体は継続する。
        /// </summary>
        private void ResolveDatabaseItem(ImportQueueItem item)
        {
            if (item.DatabaseItem != null || item.BoothId <= 0) return;

            try
            {
                item.DatabaseItem = DatabaseService.FindItemByBoothId(item.BoothId);
            }
            catch (Exception ex)
            {
                DebugLogger.LogWarning($"Failed to resolve database item (boothId={item.BoothId}): {ex.Message}");
            }

            if (item.DatabaseItem == null)
            {
                DebugLogger.LogWarning(
                    $"Database item not found for {item.PackageName} (boothId={item.BoothId}); " +
                    "BOOTH update check will be skipped for this item.");
            }
        }

        private void SaveState()
        {
            try
            {
                var state = new PersistedState
                {
                    isImporting = _isImporting,
                    currentIndex = _currentImportIndex,
                    phase = (int)_phase,
                };

                foreach (var item in _queue)
                {
                    state.items.Add(new PersistedItem
                    {
                        packagePath = item.PackagePath ?? "",
                        packageName = item.PackageName ?? "",
                        thumbnailPath = item.ThumbnailPath ?? "",
                        category = item.Category ?? "",
                        boothId = item.BoothId > 0
                            ? item.BoothId
                            : item.DatabaseItem?.GetBoothId() ?? 0,
                    });
                }

                SessionState.SetString(SessionKey, JsonUtility.ToJson(state));
            }
            catch (Exception ex)
            {
                DebugLogger.LogWarning($"Failed to save import queue state: {ex.Message}");
            }
        }

        private void RestoreState()
        {
            string json = SessionState.GetString(SessionKey, "");
            if (string.IsNullOrEmpty(json)) return;

            PersistedState? state;
            try
            {
                state = JsonUtility.FromJson<PersistedState>(json);
            }
            catch (Exception)
            {
                // 壊れた保存データで起動できなくならないようにする
                return;
            }

            if (state?.items == null) return;

            foreach (var persisted in state.items)
            {
                if (persisted == null || string.IsNullOrEmpty(persisted.packagePath)) continue;
                if (_queue.Any(x => x.PackagePath == persisted.packagePath)) continue;

                _queue.Add(new ImportQueueItem
                {
                    PackagePath = persisted.packagePath,
                    PackageName = persisted.packageName ?? "",
                    ThumbnailPath = persisted.thumbnailPath ?? "",
                    Category = persisted.category ?? "",
                    BoothId = persisted.boothId,
                    // DatabaseItem は処理直前に BoothId から再解決する
                    DatabaseItem = null,
                });
            }

            _isImporting = state.isImporting;
            _currentImportIndex = Math.Max(0, Math.Min(state.currentIndex, _queue.Count));
            _phase = Enum.IsDefined(typeof(ImportPhase), state.phase)
                ? (ImportPhase)state.phase
                : ImportPhase.Preparing;
            _needsResume = _isImporting;

            if (_queue.Count > 0 || _isImporting)
            {
                DebugLogger.Log(
                    $"Restored import queue from session state. " +
                    $"Items: {_queue.Count}, Importing: {_isImporting}, Index: {_currentImportIndex}");
            }
        }
    }
}
