using System;
using System.Collections.Generic;

namespace SpineSkia
{
    public interface ISpineAssetCache : IDisposable
    {
        int Count { get; }
        SpineAsset GetOrAdd(string key, Func<SpineAsset> factory);
        SpineAsset GetOrAdd(string key, SpineAsset asset);
        bool TryGet(string key, out SpineAsset asset);
        bool Remove(string key);
        void Clear();
        string[] GetKeys();
    }

    /// <summary>
    /// 线程安全的共享资产管理器。缓存持有每个资产的 1 个引用；
    /// Remove/Clear/Dispose 只释放缓存引用，正在被 SpineInstance 使用的资产会等最后一个实例释放后才真正释放贴图和 Shader。
    /// </summary>
    public class SpineAssetCache : ISpineAssetCache, IDisposable
    {
        private readonly object _gate = new object();
        private readonly Dictionary<string, SpineAsset> _assets = new Dictionary<string, SpineAsset>(StringComparer.Ordinal);
        private bool _disposed;

        public int Count
        {
            get { lock (_gate) return _assets.Count; }
        }

        /// <summary>按 key 获取；不存在时调用 factory 创建并接管其所有权。返回值为缓存持有，调用方不要 Dispose。</summary>
        public virtual SpineAsset GetOrAdd(string key, Func<SpineAsset> factory)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            if (factory == null) throw new ArgumentNullException(nameof(factory));

            lock (_gate)
            {
                ThrowIfDisposed();
                if (_assets.TryGetValue(key, out var existing)) return existing;
            }

            var created = factory() ?? throw new InvalidOperationException("SpineAsset 工厂返回了 null");
            try
            {
                lock (_gate)
                {
                    ThrowIfDisposed();
                    if (_assets.TryGetValue(key, out var existing))
                    {
                        created.Dispose();
                        return existing;
                    }

                    _assets[key] = created;
                    return created;
                }
            }
            catch
            {
                created.Dispose();
                throw;
            }
        }

        /// <summary>用已创建资产填充缓存；若 key 已存在则释放传入资产并返回已有资产。</summary>
        public virtual SpineAsset GetOrAdd(string key, SpineAsset asset)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            if (asset == null) throw new ArgumentNullException(nameof(asset));

            lock (_gate)
            {
                ThrowIfDisposed();
                if (_assets.TryGetValue(key, out var existing))
                {
                    if (ReferenceEquals(existing, asset)) return existing;
                    asset.Dispose();
                    return existing;
                }

                _assets[key] = asset;
                return asset;
            }
        }

        public virtual bool TryGet(string key, out SpineAsset asset)
        {
            lock (_gate)
            {
                ThrowIfDisposed();
                return _assets.TryGetValue(key, out asset);
            }
        }

        public virtual bool Remove(string key)
        {
            SpineAsset removed;
            lock (_gate)
            {
                ThrowIfDisposed();
                if (!_assets.TryGetValue(key, out removed)) return false;
                _assets.Remove(key);
            }

            removed.Dispose();
            return true;
        }

        public virtual void Clear()
        {
            List<SpineAsset> removed;
            lock (_gate)
            {
                ThrowIfDisposed();
                removed = new List<SpineAsset>(_assets.Values);
                _assets.Clear();
            }

            foreach (var asset in removed) asset.Dispose();
        }

        public string[] GetKeys()
        {
            lock (_gate)
            {
                ThrowIfDisposed();
                var keys = new string[_assets.Count];
                _assets.Keys.CopyTo(keys, 0);
                return keys;
            }
        }

        public virtual void Dispose()
        {
            List<SpineAsset> removed;
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                removed = new List<SpineAsset>(_assets.Values);
                _assets.Clear();
            }

            foreach (var asset in removed) asset.Dispose();
        }

        private void ThrowIfDisposed()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(SpineAssetCache));
        }
    }
}
