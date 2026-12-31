using System;
using System.Threading;
using System.Threading.Tasks;
using Project.Foundation.Spatial;
using Project.Import.Osm;
using Project.Map.Cache;
using Project.Map.Client;
using Project.RoadNetwork;
using UnityEditor;
using UnityEngine;

namespace Project.Geometry.Editor
{
    internal sealed class RoadNetworkAsyncFetcher
    {
        private LocalOsmCache _cache;
        private CancellationTokenSource _fetchCts;

        // Written from the worker thread, read by EditorApplication.update.
        private volatile float _fetchProgress;
        private volatile string _fetchStatus = "";
        private bool _isBusy;

        internal bool IsBusy => _isBusy;

        internal void InitializeCache()
        {
            _cache = new LocalOsmCache();
        }

        internal bool TryGetCacheStatus(GeoAreaRequest request, out bool hasCache)
        {
            hasCache = _cache != null && _cache.HasValidCache(request);
            return _cache != null;
        }

        internal void Fetch(GeoAreaRequest request, OsmDataSource source, Action<RoadNetworkData, string> onCompleted)
        {
            try
            {
                request.Validate();
            }
            catch (Exception ex)
            {
                EditorUtility.DisplayDialog("Tọa độ không hợp lệ", ex.Message, "OK");
                return;
            }

            _isBusy = true;
            _fetchProgress = 0.02f;
            _fetchStatus = $"Đang chuẩn bị tải dữ liệu bản đồ ({request.Latitude:F4}, {request.Longitude:F4}, R={request.RadiusMeters:F0}m)...";
            _fetchCts = new CancellationTokenSource();
            var token = _fetchCts.Token;
            EditorApplication.update -= UpdateFetchProgress;
            EditorApplication.update += UpdateFetchProgress;

            var client = new OverpassClient(_cache)
            {
                Source = source,
                StatusCallback = msg => _fetchStatus = msg
            };

            Task.Run(async () =>
            {
                try
                {
                    string xml = await client.FetchOsmDataAsync(request, new SyncProgress(p => _fetchProgress = p), token);

                    _fetchStatus = $"Đang phân tích {xml.Length / 1024} KB dữ liệu OSM...";
                    _fetchProgress = 0.95f;
                    token.ThrowIfCancellationRequested();

                    var parser = new OsmToRoadNetworkParser();
                    var data = parser.Parse(xml, request);
                    string usedEndpoint = client.LastUsedEndpoint;

                    EditorApplication.delayCall += () =>
                    {
                        EndFetch();
                        onCompleted(data, usedEndpoint);
                    };
                }
                catch (OperationCanceledException)
                {
                    EditorApplication.delayCall += () =>
                    {
                        EndFetch();
                        Debug.Log("[RoadNetworkEditorWindow] OSM download cancelled by user. Existing scene was left untouched.");
                    };
                }
                catch (Exception ex)
                {
                    EditorApplication.delayCall += () =>
                    {
                        EndFetch();
                        EditorUtility.DisplayDialog("Lỗi Tải Dữ Liệu OSM",
                            $"Không thể tải hoặc phân tích dữ liệu OSM:\n\n{ex.Message}\n\n" +
                            "Gợi ý: Overpass thường xuyên quá tải — chọn Data Source = 'OSM API v0.6 only', " +
                            "giảm bán kính (Radius), hoặc dùng tab 'Local OSM File'.",
                            "OK");
                    };
                }
            });
        }

        /// <summary>IProgress that invokes synchronously (System.Progress posts to the captured context, which a worker thread lacks).</summary>
        private sealed class SyncProgress : IProgress<float>
        {
            private readonly Action<float> _report;
            public SyncProgress(Action<float> report) { _report = report; }
            public void Report(float value) { _report(value); }
        }

        private void UpdateFetchProgress()
        {
            if (!_isBusy)
            {
                EditorApplication.update -= UpdateFetchProgress;
                return;
            }

            if (EditorUtility.DisplayCancelableProgressBar("Tải dữ liệu OpenStreetMap", _fetchStatus ?? "", Mathf.Clamp01(_fetchProgress)))
            {
                _fetchStatus = "Đang hủy...";
                _fetchCts?.Cancel();
            }
        }

        private void EndFetch()
        {
            _isBusy = false;
            EditorApplication.update -= UpdateFetchProgress;
            EditorUtility.ClearProgressBar();
            _fetchCts?.Dispose();
            _fetchCts = null;
        }

        internal void CancelAndDetach()
        {
            _fetchCts?.Cancel();
            EditorApplication.update -= UpdateFetchProgress;
        }
    }
}
