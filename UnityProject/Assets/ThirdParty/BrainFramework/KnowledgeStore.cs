using System;
using System.Globalization;

namespace BrainFrameWork
{
    // Lớp đại diện cho một phiên bản của Knowledge 
    public class KnowledgeSnapshot<T>
    {
        public T Value { get; }
        public string Version { get; }

        public KnowledgeSnapshot(T value, string version)
        {
            Value = value;
            Version = version;
        }
    }

    // Lớp lưu trữ Knowledge, có thể thay thế giá trị để trở thành version mới
    public class KnowledgeStore<T>
    {
        // Biến đếm phiên bản của knowledge, tăng lên mỗi khi thay đổi giá trị
        private long revision;

        // Chứa phiên bản hiện tại của knowledge
        public KnowledgeSnapshot<T> Current { get; private set; }

        public KnowledgeStore(T initialValue, long initialVersion = 0)
        {
            if (initialVersion < 0)
                throw new ArgumentOutOfRangeException(nameof(initialVersion));

            revision = initialVersion;
            Current = CreateSnapshot(initialValue, revision);
        }

        // Hàm thay thế giá trị của knowledge, tạo ra phiên bản mới 
        public KnowledgeSnapshot<T> Replace(T value)
        {
            long nextRevision = checked(revision + 1);
            var snapshot = CreateSnapshot(value, nextRevision);

            revision = nextRevision;
            Current = snapshot;
            return snapshot;
        }

        private static KnowledgeSnapshot<T> CreateSnapshot(T value, long revision)
        {
            string version = "memory:" + revision.ToString(CultureInfo.InvariantCulture);
            return new KnowledgeSnapshot<T>(value, version);
        }
    }
}