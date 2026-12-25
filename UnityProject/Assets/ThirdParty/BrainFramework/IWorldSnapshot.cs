using System;

namespace BrainFrameWork
{
    // Lớp tượng trưng cho ngữ cảnh không bị thay đổi từ thế giới thực tế
    public interface IWorldSnapshot
    {
        string Id { get; }

        // Hàm đọc dữ liệu từ snapshot dựa trên một truy vấn cụ thể, trả về dữ liệu kiểu T.
        T Read<T> (WorldQuery<T> query);
    }


    // Lớp đại diện cho một truy vấn cụ thể mà brain có thể thực hiện trên snapshot.
    public class WorldQuery<T>
    {
        public string Id { get; }
        
        public WorldQuery(string id)
        {
            if (string.IsNullOrWhiteSpace(id))
                throw new ArgumentException("A query ID is required.", nameof(id));
            Id = id;
        }
    }
}