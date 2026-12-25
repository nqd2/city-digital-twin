using System;
using System.Globalization;
using System.Text;
using BrainFrameWork;

namespace Project.Runtime.Traffic.BrainAdapter
{
    /// <summary>
    /// Deterministic conversion helpers bridging KnowledgeSnapshot.Version strings
    /// ("memory:&lt;N&gt;" or "sha256:&lt;hex&gt;") to the long? knowledgeVersion accepted by BrainScope.StepSnapshot.
    /// </summary>
    public static class KnowledgeVersionBridge
    {
        private const string MemoryPrefix = "memory:";
        private const ulong FnvOffsetBasis64 = 14695981039346656037UL;
        private const ulong FnvPrime64 = 1099511628211UL;

        /// <summary>
        /// Parses "memory:&lt;N&gt;" directly as N (when non-negative); otherwise deterministically hashes
        /// "sha256:..." or any arbitrary version string via FNV-1a 64-bit into a positive long.
        /// Returns 0 for null or whitespace strings.
        /// </summary>
        public static long ParseOrHashVersion(string versionString)
        {
            if (string.IsNullOrWhiteSpace(versionString))
                return 0L;

            string trimmed = versionString.Trim();
            if (trimmed.StartsWith(MemoryPrefix, StringComparison.OrdinalIgnoreCase))
            {
                string numericPart = trimmed.Substring(MemoryPrefix.Length);
                if (long.TryParse(numericPart, NumberStyles.Integer, CultureInfo.InvariantCulture, out long revision) &&
                    revision >= 0L)
                {
                    return revision;
                }
            }

            byte[] bytes = Encoding.UTF8.GetBytes(trimmed);
            ulong hash = FnvOffsetBasis64;
            for (int i = 0; i < bytes.Length; i++)
            {
                hash ^= bytes[i];
                hash *= FnvPrime64;
            }

            long positive = (long)(hash & 0x7FFFFFFFFFFFFFFFUL);
            return positive == 0L ? 1L : positive;
        }

        /// <summary>
        /// Nullable helper returning null when versionString is null/whitespace.
        /// </summary>
        public static long? ParseOrHashNullable(string versionString)
        {
            if (string.IsNullOrWhiteSpace(versionString))
                return null;

            return ParseOrHashVersion(versionString);
        }
    }

    /// <summary>
    /// Typed wrapper around BrainFrameWork's KnowledgeStore&lt;T&gt; or FileKnowledgeSource&lt;T&gt;
    /// that exposes both the verbatim string Version and a deterministic numeric long version
    /// compatible with BrainScope.StepSnapshot(..., long? knowledgeVersion).
    /// </summary>
    public sealed class KnowledgeVersionBridge<T>
    {
        private readonly KnowledgeStore<T> _store;
        private readonly FileKnowledgeSource<T> _fileSource;

        public KnowledgeSnapshot<T> CurrentSnapshot { get; private set; }
        public T CurrentValue => CurrentSnapshot != null ? CurrentSnapshot.Value : default(T);
        public string CurrentVersionString => CurrentSnapshot != null ? CurrentSnapshot.Version : null;
        public long CurrentNumericVersion { get; private set; }

        public KnowledgeVersionBridge(KnowledgeStore<T> store)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
            ApplySnapshot(_store.Current);
        }

        public KnowledgeVersionBridge(FileKnowledgeSource<T> fileSource, bool readImmediately = true)
        {
            _fileSource = fileSource ?? throw new ArgumentNullException(nameof(fileSource));
            if (readImmediately)
            {
                Refresh();
            }
        }

        public static long ParseOrHashVersion(string versionString)
        {
            return KnowledgeVersionBridge.ParseOrHashVersion(versionString);
        }

        /// <summary>
        /// Refreshes CurrentSnapshot from the underlying FileKnowledgeSource&lt;T&gt; or KnowledgeStore&lt;T&gt;.
        /// </summary>
        public KnowledgeSnapshot<T> Refresh()
        {
            if (_fileSource != null)
            {
                ApplySnapshot(_fileSource.Read());
            }
            else if (_store != null)
            {
                ApplySnapshot(_store.Current);
            }

            return CurrentSnapshot;
        }

        /// <summary>
        /// Replaces the value in the underlying KnowledgeStore&lt;T&gt; and updates cached versions.
        /// Throws InvalidOperationException when backed by a read-only FileKnowledgeSource&lt;T&gt;.
        /// </summary>
        public KnowledgeSnapshot<T> Replace(T value)
        {
            if (_store == null)
            {
                throw new InvalidOperationException(
                    "Replace(T) is only supported when KnowledgeVersionBridge<T> wraps a KnowledgeStore<T>.");
            }

            ApplySnapshot(_store.Replace(value));
            return CurrentSnapshot;
        }

        /// <summary>
        /// Convenience delegate target for BrainFrameworkDecisionProvider.KnowledgeVersionProvider.
        /// </summary>
        public long? GetNullableNumericVersion()
        {
            return CurrentSnapshot != null ? (long?)CurrentNumericVersion : null;
        }

        private void ApplySnapshot(KnowledgeSnapshot<T> snapshot)
        {
            CurrentSnapshot = snapshot;
            CurrentNumericVersion = KnowledgeVersionBridge.ParseOrHashVersion(
                snapshot != null ? snapshot.Version : null);
        }
    }
}
