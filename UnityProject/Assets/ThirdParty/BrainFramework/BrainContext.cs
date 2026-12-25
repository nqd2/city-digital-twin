using System;
using System.Collections.Generic;
using UnityEngine;

namespace BrainFrameWork
{
    // Lớp cung cấp ngữ cảnh và lưu trữ truy vấn
    public class BrainContext
    {
        private IWorldSnapshot snapshot; // Ngữ cảnh
        private List<string> reads = new List<string>(); // Lưu lại danh sách các truy vấn đã được đọc từ snapshot
        private bool closed; // Xác định xem còn được phép đọc dữ liệu từ snapshot nữa
        public string SnapshotId { get; } // Xác định ngữ cảnh nào đang được sử dụng trong ngữ cảnh này

        internal BrainContext(IWorldSnapshot snapshot, string snapshotId)
        {
            this.snapshot = snapshot;
            SnapshotId = snapshotId;
        }

        // Hàm truy vấn dữ liệu từ snapshot và lưu lại truy vấn
        public T Read<T>(WorldQuery<T> query)
        {
            if (closed)
                throw new InvalidOperationException("This context has expired.");

            if (query == null)
                throw new ArgumentNullException(nameof(query));

            T value = snapshot.Read(query);
            //Debug.Log($"[BrainContext] Read query '{query.Id}' from snapshot '{SnapshotId}' with value: {value}");
            reads.Add(query.Id);
            return value;
        }

        // Hàm sao chép danh sách các truy vấn đã được đọc
        public IReadOnlyList<string> CopyReads()
        {
            return reads.Count == 0 ? Array.Empty<string>() : Array.AsReadOnly(reads.ToArray());
        }

        // Hàm đóng ngữ cảnh, không cho phép đọc dữ liệu từ snapshot nữa
        public void Close()
        {
            //Debug.Log($"[BrainContext] {SnapshotId} closed");
            closed = true;
        }
    }
}