using System;
using System.Collections.Generic;
using UnityEngine;

namespace BrainFrameWork
{
    // Lớp quản lý danh sách các brain và điều phối các bước ra quyết định
    public class BrainScope<TObservation, TResult>
    {
        
        // Danh sách các brain
        private readonly Dictionary<string, Func<TObservation, TResult>> brains =
            new Dictionary<string, Func<TObservation, TResult>>(StringComparer.Ordinal);
        private List<string> brainIds = new List<string>();

        // Danh sách các brain mà selector được chọn
        private IReadOnlyList<string> registeredIds;

        // Hàm chọn brain từ dữ liệu đầu vào của brain
        private Func<TObservation, IReadOnlyList<string>, string> selector;

        // Đếm xem đây là bước ra quyết định thứ mấy của scope 
        private long stepNumber;

        // Cho biết scope có đang chạy 1 bước không, ngăn chạy 2 step lồng nhau
        private bool stepping;

        public string Id { get; }

        public BrainScope(string id)
        {
            Id = id;
            registeredIds = brainIds.AsReadOnly();
        }

        // Tạo 1 brain và đăng kí brain đó vào trong scope
        public void RegisterBrain(string brainId, Func<TObservation, TResult> evaluate)
        {
            EnsureIdle();

            if (string.IsNullOrWhiteSpace(brainId))
                throw new ArgumentException("A brain ID is required.", nameof(brainId));

            if (evaluate == null)
                throw new ArgumentNullException(nameof(evaluate));

            if (brains.ContainsKey(brainId))
                throw new InvalidOperationException(
                    $"Brain '{brainId}' is already registered in scope '{Id}'.");

            brains.Add(brainId, evaluate);
            brainIds.Add(brainId);
        }

        public void RegisterBrain(Brain<TObservation, TResult> brain)
        {
            if (brain == null)
                throw new ArgumentNullException(nameof(brain));

            RegisterBrain(brain.Id, brain.Evaluate);
        }

        // Đăng kí hàm chọn brain từ dữ liệu đầu vào của brain
        // Hàm selector nhận vào observation và danh sách brainId đã đăng kí, trả về brainId được chọn
        public void RegisterSelector(Func<TObservation, IReadOnlyList<string>, string> select)
        {
            EnsureIdle(); // Không cho phép thay đổi selector khi scope đang chạy
            selector = select ?? throw new ArgumentNullException(nameof(select));
        }

        // Hàm chạy 1 bước ra quyết định, dùng cùng 1 loại observation cho cả selector và brain
        // Trong trường hợp selector và brain đều cần cùng 1 loại observation (ví dụ: snapshot), có thể dùng hàm Step để tiện lợi hơn.
        public BrainReport<TResult> Step(TObservation observation, long? knowledgeVersion = null)
        {
            return RunStep(observation, observation, knowledgeVersion);
        }

        // Hàm chạy 1 bước ra quyết định, dùng 2 loại observation khác nhau cho selector và brain
        // Dùng trong trường hợp selector cần dữ liệu khác với brain, ví dụ: selector cần snapshot để chọn brain, nhưng brain cần dữ liệu khác để ra quyết định.
        // Khi chạy, hàm sẽ tăng stepNumber, gọi selector để chọn brain, gọi brain để ra quyết định, và trả về BrainReport lưu lại thông tin của bước ra quyết định.
        public BrainReport<TResult> RunStep(TObservation selectorObservation, TObservation brainObservation, long? knowledgeVersion)
        {
            EnsureIdle();

            if (brainIds.Count == 0)
                throw new InvalidOperationException($"Scope '{Id}' has no registered brains.");

            if (selector == null && brainIds.Count > 1)
                throw new InvalidOperationException(
                    $"Scope '{Id}' needs a selector because it has multiple brains.");

            stepping = true;

            try
            {
                // Nếu muốn lấy thông tin từ snapshot (snapshotId và các truy vấn đã đọc) và có thông tin snapshot trong report, observation phải là BrainContext.
                // observation vẫn có thể là bất kì kiểu dữ liệu nào khác, nhưng sẽ không có thông tin snapshot trong report.
                var selectorContext = (object)selectorObservation as BrainContext;
                var brainContext = (object)brainObservation as BrainContext;

                long currentStep = checked(++stepNumber);

                // Gọi selector để chọn brain
                string selectedId;
                try
                {
                    // Nếu không có selector, chọn brain đầu tiên trong danh sách brainIds
                    selectedId = selector == null ? brainIds[0] : selector(selectorObservation, registeredIds);
                    //Debug.Log($"[BrainScope] Step {currentStep} in scope '{Id}' selected brain '{selectedId}' using selector with observation: {selectorObservation}");
                }
                finally
                {
                    // Đóng selectorContext sau khi selector đã chạy xong, không cho phép đọc dữ liệu từ snapshot nữa
                    selectorContext?.Close();
                }

                // Sao chép danh sách các truy vấn đã đọc từ selectorContext để lưu vào report, nếu không có selectorContext thì trả về danh sách rỗng
                var selectorReads = selectorContext?.CopyReads() ?? Array.Empty<string>();

                // Nếu selector không chọn brain nào, trả về report với hasResult = false và result = default(TResult) (ví dụ nếu TResult là int thì result = 0, nếu TResult là string thì result = null)
                if (selectedId == null)
                {
                    return new BrainReport<TResult>(
                        Id, currentStep, null, false, default(TResult),
                        brainContext?.SnapshotId, null, selectorReads, Array.Empty<string>());
                }

                // Nếu selector chọn brain không có trong danh sách brainIds thì lỗi
                if (!brains.TryGetValue(selectedId, out var evaluate))
                    throw new InvalidOperationException(
                        $"Selector chose unregistered brain '{selectedId}' in scope '{Id}'.");

                TResult result;
                try
                {
                    result = evaluate(brainObservation);
                    //Debug.Log($"[BrainScope] Step {currentStep} in scope '{Id}' evaluated brain '{selectedId}' with result: {result} using observation: {brainObservation}");
                }
                finally
                {
                    brainContext?.Close();
                }

                return new BrainReport<TResult>(
                    Id, currentStep, selectedId, true, result,
                    brainContext?.SnapshotId, knowledgeVersion, selectorReads,
                    brainContext?.CopyReads() ?? Array.Empty<string>());
            }
            finally
            {
                stepping = false;
            }
        }

        private void EnsureIdle()
        {
            if (stepping)
                throw new InvalidOperationException($"Scope '{Id}' is already running.");
        }
    }

    [Serializable]
    public abstract class BrainScope
    {
        [SerializeField] private string scopeId;

        [SerializeReference]
        private Brain[] brains = Array.Empty<Brain>();

        [SerializeReference]
        private BrainSelector selector;

        public string Id => scopeId;

        protected IReadOnlyList<Brain> Brains => brains;
        protected BrainSelector Selector => selector;

        internal abstract void RegisterWith(BrainRuntime runtime);
    }

    [Serializable]
    public abstract class ConfiguredBrainScope<TObservation, TResult> : BrainScope
    {
        internal sealed override void RegisterWith(BrainRuntime runtime)
        {
            if (Brains.Count == 0)
                throw new InvalidOperationException(
                    $"Scope '{Id}' needs at least one brain.");

            var typedBrains = new Brain<TObservation, TResult>[Brains.Count];

            for (int i = 0; i < Brains.Count; i++)
            {
                if (!(Brains[i] is Brain<TObservation, TResult> brain))
                    throw new InvalidOperationException(
                        $"Brain at index {i} in scope '{Id}' is missing " +
                        "or has incompatible observation or result types.");

                typedBrains[i] = brain;
            }

            var typedSelector = Selector as BrainSelector<TObservation>;

            if (Selector != null && typedSelector == null)
                throw new InvalidOperationException(
                    $"Selector in scope '{Id}' has an incompatible observation type.");

            if (typedSelector == null && typedBrains.Length > 1)
                throw new InvalidOperationException(
                    $"Scope '{Id}' needs a selector because it has multiple brains.");

            var scope = runtime.CreateScope<TObservation, TResult>(Id);

            foreach (var brain in typedBrains)
                scope.RegisterBrain(brain);

            if (typedSelector != null)
                scope.RegisterSelector(typedSelector.Select);
        }
    }
    
    // Lớp bổ sung hàm StepSnapshot cho BrainScope
    // Dùng khi muốn TObservation là BrainContext, để scope lấy thông tin từ snapshot (snapshotId và các truy vấn đã đọc) mỗi bước và có thông tin snapshot trong report.
    // Hàm sẽ tạo 2 BrainContext từ snapshot, 1 cho selector và 1 cho brain, và gọi RunStep với 2 BrainContext này.
    // Tách riêng để đảm bảo tính generic của BrainScope, không bắt buộc TObservation phải là BrainContext.
    public static class BrainSnapshotExtensions
    {
        public static BrainReport<TResult> StepSnapshot<TResult>(
            this BrainScope<BrainContext, TResult> scope,
            IWorldSnapshot snapshot,
            long? knowledgeVersion = null)
        {
            if (scope == null)
                throw new ArgumentNullException(nameof(scope));

            if (snapshot == null)
                throw new ArgumentNullException(nameof(snapshot));

            string snapshotId = snapshot.Id;
            if (string.IsNullOrWhiteSpace(snapshotId))
                throw new ArgumentException(
                    "A snapshot ID is required.", nameof(snapshot));

            var selectorContext = new BrainContext(snapshot, snapshotId);
            var brainContext = new BrainContext(snapshot, snapshotId);

            return scope.RunStep(selectorContext, brainContext, knowledgeVersion);
        }
    }
}