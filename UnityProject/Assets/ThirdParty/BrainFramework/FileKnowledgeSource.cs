using System;
using System.IO;
using System.Security.Cryptography;

namespace BrainFrameWork
{
    // Lớp có thể đọc knowledge từ một file và chuyển nội dung file thành KnowledgeSnapshot<T>
    public class FileKnowledgeSource<T>
    {
        // Đường dẫn đến file knowledge
        private string path;

        // Khai báo hàm chuyển nội dung file từ dữ liệu byte thành giá trị kiểu T
        private Func<ReadOnlyMemory<byte>, T> parse;

        // Lưu trữ phiên bản hiện tại của knowledge
        private KnowledgeSnapshot<T> current;

        public FileKnowledgeSource(
            string path,
            Func<ReadOnlyMemory<byte>, T> parse)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new ArgumentException("A knowledge file path is required.", nameof(path));

            this.path = Path.GetFullPath(path);
            this.parse = parse ?? throw new ArgumentNullException(nameof(parse));
        }

        // Hàm dùng để đọc knowledge từ file và trả về KnowledgeSnapshot<T> mới nhất
        // Mã băm SHA256 của nội dung file được sử dụng để xác định phiên bản của knowledge
        public KnowledgeSnapshot<T> Read()
        {
            byte[] content = File.ReadAllBytes(path);

            string version;
            using (var sha256 = SHA256.Create())
            {
                byte[] hash = sha256.ComputeHash(content);
                version = "sha256:" +
                    BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();
            }

            if (current != null && current.Version == version)
                return current;

            T value = parse(content);
            var snapshot = new KnowledgeSnapshot<T>(value, version);
            current = snapshot;
            return snapshot;
        }
    }
}