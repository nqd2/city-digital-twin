using System.Collections.Generic;
using UnityEngine;

namespace BrainFrameWork
{
    // Lớp tượng trưng cho báo cáo lưu lại mỗi lần BrainScope chạy hàm Step
    // Lưu lại thông tin: 
        // brain nào được chọn, 
        // kết quả brain là gì,
        // các truy vấn đến snapshot khi brain và selector ra quyết định
    // Được scope trả về mỗi lần Step 
    public class BrainReport<TResult>
    {
        public string ScopeId { get; } // Scope thực hiện step
        public long StepNumber { get; } // Đây là step thứ mấy của scope
        public string BrainId { get; } // Brain được chọn
        public bool HasResult { get; } // Brain được chọn có chạy và trả về kết quả không
        public TResult Result { get; } // Kết quả của brain

        public string SnapshotId { get; } // Snapshot được dùng để cung cấp ngữ cảnh cho brain và selector
        public long? KnowledgeVersion { get; } 
        public IReadOnlyList<string> SelectorReads { get; } // Danh sách truy vấn từ selector
        public IReadOnlyList<string> BrainReads { get; } // Danh sách truy vấn từ brain

        public BrainReport(
            string scopeId,
            long stepNumber,
            string brainId,
            bool hasResult,
            TResult result,
            string snapshotId,
            long? knowledgeVersion,
            IReadOnlyList<string> selectorReads,
            IReadOnlyList<string> brainReads)
        {
            ScopeId = scopeId;
            StepNumber = stepNumber;
            BrainId = brainId;
            HasResult = hasResult;
            Result = result;
            SnapshotId = snapshotId;
            KnowledgeVersion = knowledgeVersion;
            SelectorReads = selectorReads;
            BrainReads = brainReads;
            //Debug.Log($"[BrainReport] Created report for scope '{ScopeId}', step {StepNumber}, brain '{BrainId}', hasResult: {HasResult}, result: {Result}, snapshotId: {SnapshotId}, knowledgeVersion: {KnowledgeVersion}, selectorReads: [{string.Join(", ", SelectorReads)}], brainReads: [{string.Join(", ", BrainReads)}]");
        }
    }
}