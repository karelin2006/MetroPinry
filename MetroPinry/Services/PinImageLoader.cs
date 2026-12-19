using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using MetroPinry.Models;

namespace MetroPinry.Services
{
    public static class PinImageLoader
    {
        private class RequestSlot
        {
            private int _requestId;

            public int Next()
            {
                return Interlocked.Increment(ref _requestId);
            }

            public int Current
            {
                get { return Interlocked.CompareExchange(ref _requestId, 0, 0); }
            }
        }

        private class LoadRequest
        {
            public WeakReference ImageRef;
            public RequestSlot Slot;
            public int RequestId;
            public int SessionId;
            public CancellationToken Token;
            public string Url;
            public int PinId;
            public bool IsOriginal;
        }

        private static readonly object SyncRoot = new object();
        private static readonly HttpClient Http = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(8)
        };
        private static readonly List<LoadRequest> Pending = new List<LoadRequest>();
        private static readonly Dictionary<string, byte[]> ByteCache = new Dictionary<string, byte[]>();
        private static readonly LinkedList<string> CacheOrder = new LinkedList<string>();

        private const int MaxConcurrent = 6;
        private const int MaxCacheItems = 40;
        private const int MaxCacheItemBytes = 80 * 1024;
        private const int MaxPendingItems = 120;

        private static int _activeCount;
        private static int _sessionId = 1;
        private static CancellationTokenSource _sessionCts = new CancellationTokenSource();

        public static readonly DependencyProperty PinProperty =
            DependencyProperty.RegisterAttached(
                "Pin",
                typeof(Pin),
                typeof(PinImageLoader),
                new PropertyMetadata(null, OnPinChanged));

        private static readonly DependencyProperty SlotProperty =
            DependencyProperty.RegisterAttached(
                "Slot",
                typeof(RequestSlot),
                typeof(PinImageLoader),
                new PropertyMetadata(null));

        public static Pin GetPin(DependencyObject obj)
        {
            return (Pin)obj.GetValue(PinProperty);
        }

        public static void SetPin(DependencyObject obj, Pin value)
        {
            obj.SetValue(PinProperty, value);
        }

        public static void ResetSession()
        {
            CancellationTokenSource oldCts;
            lock (SyncRoot)
            {
                _sessionId++;
                oldCts = _sessionCts;
                _sessionCts = new CancellationTokenSource();
                Pending.Clear();
            }

            try
            {
                oldCts.Cancel();
            }
            catch { }
        }

        private static void OnPinChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var img = d as Image;
            if (img == null) return;

            var slot = img.GetValue(SlotProperty) as RequestSlot;
            if (slot == null)
            {
                slot = new RequestSlot();
                img.SetValue(SlotProperty, slot);
            }

            int reqId = slot.Next();
            img.Source = null;

            var pin = e.NewValue as Pin;
            if (pin == null) return;

            bool isOriginal;
            string url = ResolveUrl(pin, out isOriginal);
            if (string.IsNullOrEmpty(url))
            {
                Debug.WriteLine("IMG SKIP (no url): #" + pin.Id);
                return;
            }

            byte[] cached = TryGetCache(url);
            if (cached != null)
            {
                ApplyBitmap(img, cached, isOriginal, pin.Id, url);
                return;
            }

            lock (SyncRoot)
            {
                if (Pending.Count >= MaxPendingItems)
                {
                    Pending.RemoveAt(0);
                }

                Pending.Add(new LoadRequest
                {
                    ImageRef = new WeakReference(img),
                    Slot = slot,
                    RequestId = reqId,
                    SessionId = _sessionId,
                    Token = _sessionCts.Token,
                    Url = url,
                    PinId = pin.Id,
                    IsOriginal = isOriginal
                });
            }

            PumpQueue();
        }

        private static string ResolveUrl(Pin pin, out bool isOriginal)
        {
            isOriginal = false;
            if (pin.Image == null) return null;

            string url = pin.Image.ResolvedThumbnailUrl;
            if (!string.IsNullOrEmpty(url))
            {
                return url;
            }

            url = pin.Image.ResolvedStandardUrl;
            if (!string.IsNullOrEmpty(url))
            {
                isOriginal = true;
                return url;
            }

            url = pin.Image.ResolvedOriginalUrl;
            if (!string.IsNullOrEmpty(url))
            {
                isOriginal = true;
                return url;
            }

            return null;
        }

        private static bool IsStale(LoadRequest req)
        {
            lock (SyncRoot)
            {
                return req.SessionId != _sessionId ||
                       req.Token.IsCancellationRequested ||
                       req.Slot.Current != req.RequestId ||
                       req.ImageRef.Target == null;
            }
        }

        private static void PumpQueue()
        {
            List<LoadRequest> toStart = null;

            lock (SyncRoot)
            {
                while (_activeCount < MaxConcurrent && Pending.Count > 0)
                {
                    int lastIdx = Pending.Count - 1;
                    var req = Pending[lastIdx];
                    Pending.RemoveAt(lastIdx);

                    if (req.SessionId != _sessionId ||
                        req.Token.IsCancellationRequested ||
                        req.Slot.Current != req.RequestId ||
                        req.ImageRef.Target == null)
                    {
                        continue;
                    }

                    _activeCount++;
                    if (toStart == null) toStart = new List<LoadRequest>();
                    toStart.Add(req);
                }
            }

            if (toStart != null)
            {
                foreach (var req in toStart)
                {
                    var ignored = ProcessRequestAsync(req);
                }
            }
        }

        private static async Task ProcessRequestAsync(LoadRequest req)
        {
            try
            {
                byte[] bytes = TryGetCache(req.Url);

                if (bytes == null)
                {
                    if (IsStale(req)) return;

                    var uri = new Uri(req.Url, UriKind.Absolute);
                    using (var resp = await Http.GetAsync(uri, HttpCompletionOption.ResponseContentRead, req.Token).ConfigureAwait(false))
                    {
                        if (IsStale(req)) return;

                        if (!resp.IsSuccessStatusCode)
                        {
                            Debug.WriteLine(string.Format("IMG HTTP {0}: #{1} {2}",
                                (int)resp.StatusCode, req.PinId, req.Url));
                            return;
                        }

                        bytes = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                    }

                    if (bytes == null || bytes.Length == 0)
                    {
                        Debug.WriteLine("IMG EMPTY: #" + req.PinId + " " + req.Url);
                        return;
                    }

                    PutCache(req.Url, bytes);
                }

                if (IsStale(req)) return;

                byte[] captured = bytes;
                Deployment.Current.Dispatcher.BeginInvoke(() =>
                {
                    var targetImg = req.ImageRef.Target as Image;
                    if (targetImg == null || IsStale(req)) return;

                    ApplyBitmap(targetImg, captured, req.IsOriginal, req.PinId, req.Url);
                });
            }
            catch (OperationCanceledException)
            {
                // штатная отмена при выходе с доски или таймауте
            }
            catch (Exception ex)
            {
                Debug.WriteLine(string.Format("IMG ERR: #{0} {1} | {2}", req.PinId, req.Url, ex.Message));
            }
            finally
            {
                lock (SyncRoot)
                {
                    if (_activeCount > 0) _activeCount--;
                }
                PumpQueue();
            }
        }

        private static void ApplyBitmap(Image img, byte[] bytes, bool isOriginal, int pinId, string url)
        {
            try
            {
                var bmp = new BitmapImage();
                bmp.CreateOptions = BitmapCreateOptions.None;
                if (isOriginal || bytes.Length > 100 * 1024)
                {
                    bmp.DecodePixelWidth = 212;
                }

                using (var ms = new MemoryStream(bytes))
                {
                    bmp.SetSource(ms);
                }

                img.Source = bmp;
                Debug.WriteLine(string.Format("IMG OK: #{0} {1}x{2} ({3} KB)",
                    pinId, bmp.PixelWidth, bmp.PixelHeight, bytes.Length / 1024));
            }
            catch (Exception ex)
            {
                Debug.WriteLine(string.Format("IMG DECODE ERR: #{0} ({1} B) {2} | {3}",
                    pinId, bytes != null ? bytes.Length : 0, url, ex.Message));
            }
        }

        private static byte[] TryGetCache(string url)
        {
            lock (SyncRoot)
            {
                byte[] bytes;
                if (ByteCache.TryGetValue(url, out bytes))
                {
                    return bytes;
                }
                return null;
            }
        }

        private static void PutCache(string url, byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0 || bytes.Length > MaxCacheItemBytes)
                return;

            lock (SyncRoot)
            {
                if (ByteCache.ContainsKey(url))
                    return;

                while (ByteCache.Count >= MaxCacheItems && CacheOrder.First != null)
                {
                    string oldest = CacheOrder.First.Value;
                    CacheOrder.RemoveFirst();
                    ByteCache.Remove(oldest);
                }

                ByteCache[url] = bytes;
                CacheOrder.AddLast(url);
            }
        }
    }
}
