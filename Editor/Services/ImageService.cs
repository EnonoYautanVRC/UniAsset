// Copyright (c) 2025-2026 sakurayuki
// This code is borrowed from AssetLibraryManager (https://github.com/MAIOTAchannel/AssetLibraryManager)
// Used with permission from MAIOTAchannel

#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditorAssetBrowser.Interfaces;
using UnityEditorAssetBrowser.Helper;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.Profiling;

namespace UnityEditorAssetBrowser.Services
{
    /// <summary>
    /// 画像操作を支援するサービスクラス
    /// テクスチャの読み込み、キャッシュ管理、アイテム画像パスの取得機能を提供する
    /// </summary>
    public class ImageServices
    {
        private static ImageServices? instance;

        /// <summary>排他制御用のロックオブジェクト</summary>
        private readonly object _lockObject = new object();
        
        /// <summary>キュー操作用のロックオブジェクト</summary>
        private readonly object _queueLock = new object();

        /// <summary>キャッシュの最大サイズ (件数ベース - 非推奨)</summary>
        // private int MAX_CACHE_SIZE = 50;

        /// <summary>キャッシュの最大容量 (バイト) - デフォルト 512MB</summary>
        private const long MAX_CACHE_MEMORY_SIZE = 512L * 1024L * 1024L;
        private const int MAX_MAIN_THREAD_ACTIONS_PER_FRAME = 2;
        private const double MAX_MAIN_THREAD_MILLISECONDS = 4.0;
        private readonly SemaphoreSlim _fileReadSemaphore = new SemaphoreSlim(4, 4);

        /// <summary>現在のキャッシュ使用量 (バイト)</summary>
        private long _currentCacheMemoryUsage = 0;

        /// <summary>
        /// 画像のキャッシュ
        /// キーは画像パス、値は読み込まれたテクスチャ
        /// </summary>
        public Dictionary<string, Texture2D> ImageCache { get; } = new Dictionary<string, Texture2D>();

        /// <summary>キャッシュ登録時のテクスチャサイズ（破棄済みでも使用量会計を戻すため保持）</summary>
        private readonly Dictionary<string, long> _cacheSizes = new Dictionary<string, long>();

        /// <summary>LRU管理用のアクセス順序</summary>
        private readonly LinkedList<string> _accessOrder = new LinkedList<string>();

        /// <summary>現在表示中の画像パス</summary>
        private readonly HashSet<string> _currentVisibleImages = new HashSet<string>();

        /// <summary>画像パスとLinkedListNodeのマッピング</summary>
        private readonly Dictionary<string, LinkedListNode<string>> _nodeMap = new Dictionary<string, LinkedListNode<string>>();

        /// <summary>現在読み込み中の画像パス</summary>
        private readonly HashSet<string> _loadingImages = new HashSet<string>();
        private readonly Dictionary<string, double> _failedImages = new Dictionary<string, double>();
        private const double FAILED_IMAGE_RETRY_SECONDS = 30.0;

        /// <summary>プレースホルダーテクスチャ</summary>
        private Texture2D? _placeholderTexture;

        /// <summary>メインスレッド処理キュー</summary>
        private readonly Queue<Action> _mainThreadQueue = new Queue<Action>();

        /// <summary>キュー処理が EditorApplication.update に購読中かどうか（_queueLock で保護）</summary>
        private bool _queueProcessingSubscribed;

        /// <summary>メインスレッドの SynchronizationContext（購読切替をメインスレッドで行うため）</summary>
        private readonly SynchronizationContext? _mainThreadContext;

        private ImageServices()
        {
            _mainThreadContext = SynchronizationContext.Current;
        }

        /// <summary>再描画要求の宛先ウィンドウ（UniAssetウィンドウのみ）</summary>
        private static EditorWindow? _repaintTarget;

        /// <summary>再描画要求が予約済みかどうか（1フレーム1回に集約）</summary>
        private static int _repaintQueued;

        /// <summary>
        /// 再描画要求の宛先ウィンドウを登録する
        /// </summary>
        public static void RegisterRepaintTarget(EditorWindow window)
        {
            _repaintTarget = window;
        }

        /// <summary>
        /// 再描画要求の宛先ウィンドウの登録を解除する
        /// </summary>
        public static void UnregisterRepaintTarget(EditorWindow window)
        {
            if (_repaintTarget == window) _repaintTarget = null;
        }

        /// <summary>
        /// UniAssetウィンドウの再描画を要求する
        /// フォーカス中のウィンドウ（SceneView等）には触らず、要求は1フレーム1回に集約される。
        /// ウィンドウが登録されていない場合は何もしない。
        /// </summary>
        public static void RequestRepaint()
        {
            if (_repaintTarget == null) return;
            if (Interlocked.Exchange(ref _repaintQueued, 1) == 1) return;
            EditorApplication.delayCall += () =>
            {
                Interlocked.Exchange(ref _repaintQueued, 0);
                if (_repaintTarget != null) _repaintTarget.Repaint();
            };
        }

        /// <summary>
        /// シングルトンインスタンスを取得
        /// インスタンスが存在しない場合は新規作成する
        /// </summary>
        public static ImageServices Instance
        {
            get
            {
                if (instance == null)
                {
                    instance = new ImageServices();
                    instance.InitializePlaceholder();
                    // キュー処理の購読は enqueue 時に行い、空になったら解除する
                }
                return instance;
            }
        }

        /// <summary>
        /// テクスチャを読み込む
        /// キャッシュに存在する場合はキャッシュから返す
        /// </summary>
        /// <param name="path">読み込むテクスチャのパス</param>
        /// <returns>読み込まれたテクスチャ（読み込みに失敗した場合はnull）</returns>
        public Texture2D? LoadTexture(string path)
        {
            if (string.IsNullOrEmpty(path)) return GetPlaceholderTexture();

            lock (_lockObject)
            {
                if (TryGetLiveCachedTexture(path, out var cachedTexture))
                {
                    // LRU更新
                    UpdateAccessOrder(path);
                    return cachedTexture;
                }

                // 既に読み込み中の場合はプレースホルダーを返す
                if (_loadingImages.Contains(path))
                {
                    return GetPlaceholderTexture();
                }
            }

            LoadTextureAsync(path, priority: 1);
            return GetPlaceholderTexture();
        }

        /// <summary>
        /// 生存しているキャッシュ済みテクスチャを取得する（_lockObject 保持中に呼ぶこと）
        /// UnloadUnusedAssets 等で破棄されたテクスチャ（fake null）が残っていた場合は
        /// エントリを破棄して false を返し、呼び出し側で再読み込みへ回す
        /// </summary>
        private bool TryGetLiveCachedTexture(string path, out Texture2D? texture)
        {
            texture = null;
            if (!ImageCache.TryGetValue(path, out var cachedTexture)) return false;
            if (cachedTexture == null)
            {
                RemoveFromCache(path);
                return false;
            }
            texture = cachedTexture;
            return true;
        }

        /// <summary>
        /// プレースホルダーテクスチャを取得する（破棄されていたら再生成）
        /// </summary>
        private Texture2D? GetPlaceholderTexture()
        {
            if (_placeholderTexture == null) InitializePlaceholder();
            return _placeholderTexture;
        }

        /// <summary>
        /// メインスレッドで実行する処理をキューへ追加し、必要ならキュー処理を開始する
        /// キュー自体はロックで保護されるため別スレッドから呼んでもよいが、
        /// EditorApplication.update の購読切替はメインスレッドで行う
        /// </summary>
        private void EnqueueMainThreadAction(Action action)
        {
            lock (_queueLock)
            {
                _mainThreadQueue.Enqueue(action);
            }
            EnsureQueueProcessingSubscribed();
        }

        private void EnsureQueueProcessingSubscribed()
        {
            if (_mainThreadContext != null
                && SynchronizationContext.Current != _mainThreadContext)
            {
                _mainThreadContext.Post(_ => EnsureQueueProcessingSubscribed(), null);
                return;
            }

            lock (_queueLock)
            {
                if (_queueProcessingSubscribed || _mainThreadQueue.Count == 0) return;
                _queueProcessingSubscribed = true;
            }
            EditorApplication.update += ProcessMainThreadQueue;
        }

        /// <summary>
        /// メインスレッドキューの処理
        /// キューが空になったら EditorApplication.update の購読を解除する
        /// </summary>
        private void ProcessMainThreadQueue()
        {
            var processCount = 0;
            double startTime = EditorApplication.timeSinceStartup;
            while (processCount < MAX_MAIN_THREAD_ACTIONS_PER_FRAME &&
                   EditorApplication.timeSinceStartup - startTime
                       < MAX_MAIN_THREAD_MILLISECONDS / 1000.0)
            {
                Action? action = null;
                lock (_queueLock)
                {
                    if (_mainThreadQueue.Count > 0)
                    {
                        action = _mainThreadQueue.Dequeue();
                    }
                }

                if (action == null) break;

                action.Invoke();
                processCount++;
            }

            lock (_queueLock)
            {
                if (_mainThreadQueue.Count > 0 || !_queueProcessingSubscribed) return;
                _queueProcessingSubscribed = false;
            }
            EditorApplication.update -= ProcessMainThreadQueue;
        }

        /// <summary>
        /// 大きい画像の非同期読み込み（Task.Run版）
        /// </summary>
        private async Task LoadLocalImageAsync(string path, Action<Texture2D?>? onComplete)
        {
            await _fileReadSemaphore.WaitAsync();
            bool releaseOnWorker = true;
            try
            {
                if (!File.Exists(path))
                {
                    EnqueueLoadFailure(path, onComplete);
                    return;
                }

                var bytes = await Task.Run(() => File.ReadAllBytes(path));
                
                // メインスレッドでテクスチャ作成
                EnqueueMainThreadAction(() => {
                    try
                    {
                        CreateTextureFromBytesSync(path, bytes, onComplete);
                    }
                    finally
                    {
                        _fileReadSemaphore.Release();
                    }
                });
                // Keep the slot until texture creation releases the source byte array. This
                // prevents fast disks from filling the main-thread queue with image buffers.
                releaseOnWorker = false;
            }
            catch (Exception ex)
            {
                DebugLogger.LogError(string.Format(LocalizationService.Instance.GetString("error_large_image_load_failed"), path, ex.Message));
                EnqueueLoadFailure(path, onComplete);
            }
            finally
            {
                if (releaseOnWorker) _fileReadSemaphore.Release();
            }
        }

        private void EnqueueLoadFailure(string path, Action<Texture2D?>? onComplete)
        {
            EnqueueMainThreadAction(() =>
            {
                lock (_lockObject)
                {
                    _loadingImages.Remove(path);
                    _failedImages[path] = EditorApplication.timeSinceStartup;
                }
                onComplete?.Invoke(null);
                RequestRepaint();
            });
        }

        /// <summary>
        /// バイト配列からテクスチャを作成（同期版）
        /// </summary>
        private void CreateTextureFromBytesSync(string path, byte[] bytes, Action<Texture2D?>? onComplete)
        {
            Texture2D? texture = null;

            try
            {
                texture = new Texture2D(2, 2);
                if (ImageConversion.LoadImage(texture, bytes))
                {
                    AddToCache(path, texture);
                }
                else
                {
                    UnityEngine.Object.DestroyImmediate(texture);
                    texture = null;
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError(string.Format(LocalizationService.Instance.GetString("error_texture_creation_failed"), path, ex.Message));
                if (texture != null)
                {
                    UnityEngine.Object.DestroyImmediate(texture);
                    texture = null;
                }
            }
            
            lock (_lockObject) { _loadingImages.Remove(path); }
            onComplete?.Invoke(texture);
            
            // UI更新
            RequestRepaint();
        }

        /// <summary>
        /// テクスチャを非同期で読み込む
        /// </summary>
        public void LoadTextureAsync(string path, Action<Texture2D?>? onComplete = null, int priority = 0)
        {
            if (string.IsNullOrEmpty(path))
            {
                onComplete?.Invoke(null);
                return;
            }

            lock (_lockObject)
            {
                // 既にキャッシュに存在する場合（破棄済みならエントリを捨てて再読み込みへ）
                if (TryGetLiveCachedTexture(path, out var cachedTexture))
                {
                    UpdateAccessOrder(path);
                    onComplete?.Invoke(cachedTexture);
                    return;
                }

                // 既に読み込み中の場合はスキップ
                if (_loadingImages.Contains(path))
                {
                    return;
                }

                if (_failedImages.TryGetValue(path, out double failedAt))
                {
                    if (EditorApplication.timeSinceStartup - failedAt < FAILED_IMAGE_RETRY_SECONDS)
                    {
                        onComplete?.Invoke(null);
                        return;
                    }
                    _failedImages.Remove(path);
                }

                _loadingImages.Add(path);
            }

            if (path.StartsWith("http://") || path.StartsWith("https://"))
            {
                LoadUrlImage(path, onComplete);
            }
            else
            {
                _ = LoadLocalImageAsync(path, onComplete);
            }
        }

        /// <summary>
        /// URLから画像を読み込む
        /// </summary>
        private void LoadUrlImage(string url, Action<Texture2D?>? onComplete)
        {
            // DebugLogger.Log($"Async load started (URL): {url}");
            EnqueueMainThreadAction(async () =>
            {
                using (var uwr = UnityWebRequestTexture.GetTexture(url))
                {
                    var op = uwr.SendWebRequest();
                    while (!op.isDone) await Task.Yield();

                    if (uwr.result != UnityWebRequest.Result.Success)
                    {
                        DebugLogger.LogWarning($"Failed to download image: {url}\n{uwr.error}");
                        lock(_lockObject) { _loadingImages.Remove(url); }
                        onComplete?.Invoke(null);
                    }
                    else
                    {
                        var texture = DownloadHandlerTexture.GetContent(uwr);
                        if (texture != null)
                        {
                            AddToCache(url, texture);
                        }
                        lock(_lockObject) { _loadingImages.Remove(url); }
                        onComplete?.Invoke(texture);

                        RequestRepaint();
                    }
                }
            });
        }

        /// <summary>
        /// 画像キャッシュをクリア
        /// </summary>
        public void ClearCache()
        {
            DebugLogger.Log($"Clearing image cache. Count: {ImageCache.Count}");
            
            lock (_lockObject)
            {
                foreach (var texture in ImageCache.Values)
                {
                    if (texture != null && texture != _placeholderTexture)
                    {
                        try
                        {
                            UnityEngine.Object.DestroyImmediate(texture);
                        }
                        catch {}
                    }
                }

                ImageCache.Clear();
                _cacheSizes.Clear();
                _accessOrder.Clear();
                _nodeMap.Clear();
                _currentVisibleImages.Clear();
                _loadingImages.Clear();
                _failedImages.Clear();
                _currentCacheMemoryUsage = 0;
            }
        }

        /// <summary>
        /// ImageServiceインスタンスを破棄し、イベントハンドラーをクリーンアップ
        /// </summary>
        public void Dispose()
        {
            try
            {
                lock (_queueLock)
                {
                    _queueProcessingSubscribed = false;
                }
                EditorApplication.update -= ProcessMainThreadQueue;
                ClearCache();
                
                if (_placeholderTexture != null)
                {
                    UnityEngine.Object.DestroyImmediate(_placeholderTexture);
                    _placeholderTexture = null;
                }
            }
            catch {}
            finally
            {
                instance = null;
            }
        }

        /// <summary>
        /// 現在表示中のアイテムの画像を再読み込み
        /// </summary>
        public void ReloadCurrentItemsImages(IEnumerable<IDatabaseItem> items)
        {
            foreach (var item in items)
            {
                string imagePath = item.GetImagePath();
                if (!string.IsNullOrEmpty(imagePath))
                {
                    if (imagePath.StartsWith("http") || File.Exists(imagePath))
                    {
                        LoadTexture(imagePath);
                    }
                }
            }
        }

        /// <summary>
        /// 表示中アイテムの画像を更新し、不要な画像を削除
        /// </summary>
        public void UpdateVisibleImages(IEnumerable<IDatabaseItem> visibleItems)
        {
            var newVisibleImages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 新しく表示されるアイテムの画像パス収集
            foreach (var item in visibleItems)
            {
                string imagePath = item.GetImagePath();

                if (!string.IsNullOrEmpty(imagePath))
                {
                    newVisibleImages.Add(imagePath);

                    bool needLoad;
                    lock (_lockObject)
                    {
                        // キャッシュにない、または破棄済み（fake null）の場合のみ読み込み
                        needLoad = !TryGetLiveCachedTexture(imagePath, out _);
                    }

                    if (needLoad)
                    {
                         if (imagePath.StartsWith("http") || File.Exists(imagePath))
                         {
                             // LoadTexture内部でロックを取得するのでここでは取得しない
                             LoadTexture(imagePath);
                         }
                    }
                }
            }
            
            lock (_lockObject)
            {
                if (_currentVisibleImages.SetEquals(newVisibleImages)) return;
                _currentVisibleImages.Clear();
                foreach (var path in newVisibleImages)
                {
                    _currentVisibleImages.Add(path);
                }
            }

        }

        /// <summary>
        /// キャッシュにテクスチャを追加
        /// </summary>
        private void AddToCache(string path, Texture2D texture)
        {
            // ウィンドウを閉じている間の UnloadUnusedAssets で破棄され、
            // fake null のままキャッシュに残ってサムネが消えるのを防ぐ。
            // 明示的な DestroyImmediate（eviction / ClearCache）は従来どおり効く
            texture.hideFlags = HideFlags.DontUnloadUnusedAsset;
            long textureSize = Profiler.GetRuntimeMemorySizeLong(texture);

            lock (_lockObject)
            {
                // キャッシュサイズ制限チェック (容量ベース)
                while (_currentCacheMemoryUsage + textureSize > MAX_CACHE_MEMORY_SIZE && ImageCache.Count > 0)
                {
                    if (!RemoveOldestItem()) break;
                }

                if (ImageCache.ContainsKey(path)) RemoveFromCache(path);

                var node = _accessOrder.AddLast(path);
                ImageCache[path] = texture;
                _cacheSizes[path] = textureSize;
                
                _nodeMap[path] = node;
                _currentCacheMemoryUsage += textureSize;
                // DebugLogger.Log($"Added to cache: {path} (Size: {textureSize / 1024} KB, Total: {_currentCacheMemoryUsage / 1024 / 1024} MB)");
            }
        }

        /// <summary>
        /// LRUアクセス順序を更新
        /// </summary>
        private void UpdateAccessOrder(string path)
        {
            if (_nodeMap.TryGetValue(path, out var node))
            {
                _accessOrder.Remove(node);
                node = _accessOrder.AddLast(path);
                _nodeMap[path] = node;
            }
        }

        /// <summary>
        /// 最も古いアイテムをキャッシュから削除
        /// </summary>
        private bool RemoveOldestItem()
        {
            var node = _accessOrder.First;
            while (node != null && _currentVisibleImages.Contains(node.Value))
                node = node.Next;

            if (node == null) return false;
            RemoveFromCache(node.Value);
            return true;
        }
        
        /// <summary>
        /// キャッシュから画像を削除
        /// </summary>
        private void RemoveFromCache(string path)
        {
            if (ImageCache.TryGetValue(path, out var texture))
            {
                // 登録時のサイズで会計を戻す（破棄済み fake null でも減算漏れしない）
                if (_cacheSizes.TryGetValue(path, out var storedSize))
                {
                    _currentCacheMemoryUsage -= storedSize;
                    _cacheSizes.Remove(path);
                }
                else if (texture != null)
                {
                    _currentCacheMemoryUsage -= Profiler.GetRuntimeMemorySizeLong(texture);
                }
                if (_currentCacheMemoryUsage < 0) _currentCacheMemoryUsage = 0;

                if (texture != null)
                {
                    UnityEngine.Object.DestroyImmediate(texture);
                }
                ImageCache.Remove(path);
            }

            if (_nodeMap.TryGetValue(path, out var node))
            {
                _accessOrder.Remove(node);
                _nodeMap.Remove(path);
            }
        }

        private void InitializePlaceholder()
        {
            if (_placeholderTexture != null) return;

            _placeholderTexture = new Texture2D(100, 100)
            {
                // 生成テクスチャと同じく UnloadUnusedAssets での破棄を防ぐ
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            var pixels = new Color32[100 * 100];
            
            for (int y = 0; y < 100; y++)
            {
                for (int x = 0; x < 100; x++)
                {
                    var isWhite = (x / 10 + y / 10) % 2 == 0;
                    pixels[y * 100 + x] = isWhite
                        ? new Color32(240, 240, 240, 255)
                        : new Color32(200, 200, 200, 255);
                }
            }
            
            _placeholderTexture.SetPixels32(pixels);
            _placeholderTexture.Apply();
        }
    }
}
