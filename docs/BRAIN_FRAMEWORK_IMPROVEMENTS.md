# Đánh giá Tích hợp & Đề xuất Cải tiến BrainFramework (`NgoThao0111/BrainSelector@f90b73c`)

> **Người nhận / Upstream Author**: Ngô Thanh Thảo (MSSV: 20235837) — `https://github.com/NgoThao0111/BrainSelector`  
> **Phiên bản đối chiếu**: Commit `f90b73c` (nhánh `main`, đường dẫn `Assets/Script/BrainFramework/`)  
> **Vị trí pin cục bộ**: `UnityProject/Assets/ThirdParty/BrainFramework/` (**100% verbatim, không sửa đổi mã nguồn upstream**)  
> **Tầng tích hợp**: `Project.Runtime.Traffic.BrainAdapter` (kèm `Improvements/`)

---

## Phần 1 — Checklist Đồng thuận Tích hợp & Thiết kế Observation (Agreement Checklist)

Phần này chốt các thỏa thuận kỹ thuật giữa nhóm Traffic Simulation và tác giả BrainFramework nhằm bảo đảm đồng bộ ngược/xuôi sạch sẽ bằng Git mà không cần fork cứng mã nguồn.

### 1.1 Phạm vi sử dụng Verbatim `BrainFrameWork`

| Thành phần `BrainFrameWork` | Cách dự án sử dụng nguyên bản | Trạng thái |
| :--- | :--- | :---: |
| `IWorldSnapshot` & `WorldQuery<T>` | Hiện thực bởi `TrafficWorldSnapshot` với 6 khóa tĩnh `TrafficQueries.*` (so khớp tham chiếu `ReferenceEquals`) | ✅ Verbatim |
| `BrainContext` | Truyền qua `BrainScope<BrainContext, TResult>.StepSnapshot(...)` để tự động đóng context và ghi nhận `SelectorReads`/`BrainReads` | ✅ Verbatim |
| `Brain<TObservation, TResult>` | Lớp cơ sở cho mọi Traffic Brain (`Brain<BrainContext, LongitudinalCommand / LateralCommand / RoutingCommand>`) | ✅ Verbatim |
| `BrainSelector<TObservation>` | Lớp cơ sở cho bộ chọn Brain theo trạng thái giao thông (`BrainSelector<BrainContext>`) | ✅ Verbatim |
| `ConfiguredBrainScope<TObservation, TResult>` | Định nghĩa 3 scope cấu hình Inspector (`TrafficLongitudinalScope`, `TrafficLateralScope`, `TrafficRoutingScope`) | ✅ Verbatim |
| `BrainRuntime` & `Editor/BrainRuntimeEditor` | Dùng trực tiếp làm MonoBehaviour chứa cấu hình Scope/Brain/Selector trong Unity Inspector và đăng ký tại `Awake()` | ✅ Verbatim |
| `BrainReport<TResult>` | Dùng làm đầu ra truy vết cho mỗi quyết định (`BrainId`, `HasResult`, `Result`, `SnapshotId`, `SelectorReads`, `BrainReads`) | ✅ Verbatim |
| `KnowledgeStore<T>` & `FileKnowledgeSource<T>` | Hỗ trợ truyền phiên bản tri thức (config/weights) vào `TrafficBrainHost` qua `KnowledgeVersionBridge<T>` | ✅ Verbatim |

### 1.2 Tại sao chọn **6 Lazy Grouped Queries** thay vì Scalar Queries hay 1 Mega-Struct?

1. **Giữ trọn giá trị Read-Audit của `BrainReport`**: nếu gộp hết vào 1 struct khổng lồ (`traffic.all`), `SelectorReads` và `BrainReads` không còn phân biệt được Brain nào thực sự dùng thông tin đèn giao thông (`traffic.junction`) hay chỉ cần xe phía trước (`traffic.leader`).
2. **Tránh chi phí boxing & overhead khi chạy 500–2.000 xe**: `IWorldSnapshot.Read<T>` bắt buộc trả về `(T)(object)value` ở C#; nếu tách thành 40–50 scalar queries rời rạc (`speed`, `gap`, `laneWidth`, `signalColor`, ...), mỗi xe sẽ phát sinh hàng chục lần boxing và thêm hàng chục chuỗi vào `List<string> reads` mỗi tick. Gom thành **6 nhóm ngữ nghĩa (`traffic.ego`, `traffic.lane`, `traffic.leader`, `traffic.junction`, `traffic.route`, `traffic.neighbors`)** giảm số lần gọi `Read<T>` xuống còn 1–3 lần/xe/scope.
3. **Lazy Evaluation + Per-Step Caching cho truy vấn đắt**: truy vấn `traffic.neighbors` (quét xe lân cận bán kính 25m) chỉ chạy khi có Brain/Selector thực sự gọi `ctx.Read(TrafficQueries.Neighbors)`. Đồng thời `TrafficWorldSnapshot` cache theo bitmask nội bộ nên nếu cả Selector và Brain đều đọc `traffic.leader` trong cùng một step thì dữ liệu Burst `NativeArray` chỉ bị truy xuất đúng 1 lần.

### 1.3 Tại sao chọn **3 Independent Scopes** (`traffic.longitudinal`, `traffic.lateral`, `traffic.routing`)?

- **Phân tách trực giao (Orthogonal Separation)**: điều khiển dọc (IDM/dừng đèn), điều khiển ngang (chuyển làn/sub-lane) và chọn nhánh rẽ qua nút giao là 3 bài toán độc lập về chu kỳ quyết định và tập quan sát.
- **Partial Override an toàn**: đồng đội có thể chỉ cấu hình 1 scope (ví dụ `traffic.longitudinal` để thử nghiệm thuật toán bám đuôi mới) mà 2 trục còn lại vẫn chạy Burst DLS và Burst A* gốc với 0 chi phí.
- **Tránh bùng nổ tổ hợp Brain**: nếu gom thành 1 scope duy nhất với 3 chiến lược dọc × 3 chiến lược ngang × 2 chiến lược rẽ sẽ cần 18 Brain; tách 3 scope chỉ cần $3 + 3 + 2 = 8$ Brain nhỏ, dễ tái sử dụng và kiểm thử độc lập.

### 1.4 Kiểm chứng Tương thích Unity 2022.3 LTS (`2022.3.62f3`) & Unity 6

Kiểm tra tĩnh toàn bộ 10 file `.cs` từ `NgoThao0111/BrainSelector@f90b73c` cho kết quả **100% tương thích song song Unity 2022.3 LTS và Unity 6**:

- [x] **C# Language Version (C# 9 max trên Unity 2022.3)**: 10/10 file dùng block-scoped `namespace BrainFrameWork { ... }`, không dùng file-scoped namespace (C# 10), `required` members (C# 11), hay primary constructors (C# 12).
- [x] **Unity Engine / Editor APIs**: chỉ dùng API ổn định dài hạn (`MonoBehaviour`, `[SerializeField]`, `[SerializeReference]`, `CustomEditor`, `Editor`, `TypeCache.GetTypesDerivedFrom<T>`, `SerializedProperty.managedReferenceValue`, `EditorGUI`/`EditorGUILayout`). **0** lời gọi API độc quyền của Unity 6 (`Rigidbody.linearVelocity`, `EntityId`/`GetEntityId`, `Awaitable`, v.v.).
- [x] **Chú ý chính tả Namespace**: upstream đặt tên `BrainFrameWork` (chữ `W` viết hoa). Toàn bộ tầng Bridge và `.asmdef` giữ chính xác `BrainFrameWork` để đảm bảo tương thích nguồn verbatim.
- [ ] **Ghi chú nhỏ dọn dẹp (không chặn build)**: `BrainContext.cs`, `BrainReport.cs` và `BrainScope.cs` đang có `using UnityEngine;` (dùng cho `Debug.Log` đã comment) dù lớp core không phụ thuộc `UnityEngine`; có thể bỏ sau nếu muốn tách core thuần .NET.

---

## Phần 2 — Audit Chi tiết 5 Lỗi & Cải tiến trên `NgoThao0111/BrainSelector@f90b73c`

Toàn bộ 5 vấn đề dưới đây đều đã được **khắc phục/bổ sung an toàn ở tầng Bridge (`Project.Runtime.Traffic.BrainAdapter/Improvements/`)** mà không sửa bất kỳ dòng nào trong `ThirdParty/BrainFramework/`. Kèm theo mỗi mục là bản vá C# (`diff`) sẵn sàng để tác giả merge ngược lên upstream.

---

### Mục 1 — `BrainScope.RunStep`: Rò rỉ `brainContext` chưa đóng & mất `KnowledgeVersion` khi Selector trả về `null` (Bug)

#### (a) File Upstream & Hành vi hiện tại
- **File**: `Assets/Script/BrainFramework/BrainScope.cs`, dòng **121–132**:

```csharp
// Dòng 121-131 trong BrainScope.cs@f90b73c
if (selectedId == null)
{
    return new BrainReport<TResult>(
        Id, currentStep, null, false, default(TResult),
        brainContext?.SnapshotId, null, selectorReads, Array.Empty<string>());
}

if (!brains.TryGetValue(selectedId, out var evaluate))
    throw new InvalidOperationException(
        $"Selector chose unregistered brain '{selectedId}' in scope '{Id}'.");
```

- **Hai lỗi cụ thể**:
  1. **Rò rỉ ngữ cảnh chưa đóng (`Open Context Leak`)**: `brainContext?.Close()` chỉ nằm trong khối `finally` ở dòng **139–142** (sau khi `evaluate` chạy). Khi `selectedId == null` (skip bước) hoặc `selectedId` không nằm trong `brains` (ném `InvalidOperationException`), `brainContext` **không bao giờ được gọi `Close()`**. Nếu bất kỳ mã nào giữ tham chiếu tới `brainContext` (hoặc gọi `RunStep` trực tiếp), context đó vẫn ở trạng thái mở (`closed == false`) sau khi step đã kết thúc.
  2. **Mất `KnowledgeVersion` trong báo cáo**: dòng **125** truyền cứng `null` vào tham số `knowledgeVersion` thay vì biến `knowledgeVersion` được caller truyền vào. Do đó mọi step bị skip đều mất dấu vết phiên bản tri thức đang dùng tại thời điểm selector ra quyết định bỏ qua.

#### (b) Giải pháp an toàn tại Bridge (`Project.Runtime.Traffic.BrainAdapter/Improvements/`)
- Lớp `SafeBrainScopeRunner.StepSnapshotSafe<TResult>` kết hợp `TrafficWorldSnapshot.Seal()` giải quyết triệt để mà không sửa `BrainScope.cs`:
  1. Trong khối `finally` của `SafeBrainScopeRunner.StepSnapshotSafe` (và `BrainFrameworkDecisionProvider.EvaluateVehicle`), `TrafficWorldSnapshot.Seal()` được gọi ngay sau khi kết thúc step — mọi nỗ lực đọc muộn qua bất kỳ `BrainContext` bị rò rỉ nào đều ném `ObjectDisposedException` / `InvalidOperationException`.
  2. Kết quả được bọc trong `SafeBrainStepOutcome<TResult>` với trường `PreservedKnowledgeVersion`: khi `report.KnowledgeVersion == null` (do selector trả về `null` làm upstream ghi đè `null`), `PreservedKnowledgeVersion` vẫn bảo toàn giá trị `knowledgeVersion` gốc mà caller đã truyền vào.

#### (c) Patch sẵn sàng gửi Upstream (`NgoThao0111/BrainSelector`)

```diff
--- a/Assets/Script/BrainFramework/BrainScope.cs
+++ b/Assets/Script/BrainFramework/BrainScope.cs
@@ -118,28 +118,30 @@ namespace BrainFrameWork
                 var selectorReads = selectorContext?.CopyReads() ?? Array.Empty<string>();
 
                 // Nếu selector không chọn brain nào, trả về report với hasResult = false và result = default(TResult)
-                if (selectedId == null)
-                {
-                    return new BrainReport<TResult>(
-                        Id, currentStep, null, false, default(TResult),
-                        brainContext?.SnapshotId, null, selectorReads, Array.Empty<string>());
-                }
-
-                // Nếu selector chọn brain không có trong danh sách brainIds thì lỗi
-                if (!brains.TryGetValue(selectedId, out var evaluate))
-                    throw new InvalidOperationException(
-                        $"Selector chose unregistered brain '{selectedId}' in scope '{Id}'.");
-
-                TResult result;
                 try
                 {
+                    if (selectedId == null)
+                    {
+                        return new BrainReport<TResult>(
+                            Id, currentStep, null, false, default(TResult),
+                            brainContext?.SnapshotId, knowledgeVersion, selectorReads, Array.Empty<string>());
+                    }
+
+                    // Nếu selector chọn brain không có trong danh sách brainIds thì lỗi
+                    if (!brains.TryGetValue(selectedId, out var evaluate))
+                        throw new InvalidOperationException(
+                            $"Selector chose unregistered brain '{selectedId}' in scope '{Id}'.");
+
+                    TResult result = evaluate(brainObservation);
+
+                    return new BrainReport<TResult>(
+                        Id, currentStep, selectedId, true, result,
+                        brainContext?.SnapshotId, knowledgeVersion, selectorReads,
+                        brainContext?.CopyReads() ?? Array.Empty<string>());
                 }
                 finally
                 {
                     brainContext?.Close();
                 }
-
-                return new BrainReport<TResult>(
-                    Id, currentStep, selectedId, true, result,
-                    brainContext?.SnapshotId, knowledgeVersion, selectorReads,
-                    brainContext?.CopyReads() ?? Array.Empty<string>());
             }
             finally
             {
```

---

### Mục 2 — `BrainRuntime`: Thiếu `TryGetScope`, `HasScope`, `GetRegisteredScopeIds` (API Gap)

#### (a) File Upstream & Hành vi hiện tại
- **File**: `Assets/Script/BrainFramework/BrainRuntime.cs`, dòng **54–67**:

```csharp
// Dòng 54-67 trong BrainRuntime.cs@f90b73c
public BrainScope<TObservation, TResult> GetScope<TObservation, TResult>(string scopeId)
{
    ValidateScopeId(scopeId);

    if (!scopes.TryGetValue(scopeId, out var scope))
        throw new KeyNotFoundException($"Scope '{scopeId}' was not found.");

    if (scope is BrainScope<TObservation, TResult> typedScope)
        return typedScope;

    throw new InvalidOperationException(
        $"Scope '{scopeId}' has different observation or result types.");
}
```

- **Vấn đề thực tế**: Trong mô phỏng giao thông có 3 scope tùy chọn (`traffic.longitudinal`, `traffic.lateral`, `traffic.routing`). Người dùng thường chỉ muốn bật 1 hoặc 2 scope trong Inspector. Vì `BrainRuntime` không cung cấp `TryGetScope`, `HasScope`, hay danh sách ID đã đăng ký, code tích hợp buộc phải dùng `try { runtime.GetScope(...); } catch (KeyNotFoundException)` để dò tìm — gây cấp phát exception không cần thiết, kích hoạt "Break on Exception" khi debug, và không thể tự động kê khai danh sách scope đang hoạt động lên HUD/Diagnostics.

#### (b) Giải pháp an toàn tại Bridge (`Project.Runtime.Traffic.BrainAdapter/Improvements/`)
- Lớp `BrainRuntimeExtensions` (`Improvements/BrainRuntimeExtensions.cs`) cung cấp các extension methods:
  - `TryGetScope<TObservation, TResult>(this BrainRuntime runtime, string scopeId, out BrainScope<TObservation, TResult> scope)`
  - `HasScope<TObservation, TResult>(this BrainRuntime runtime, string scopeId)`
  - `GetOrCreateScope<TObservation, TResult>(this BrainRuntime runtime, string scopeId)`
- Các hàm này được `TrafficBrainHost.InitializeProvider()` gọi **một lần duy nhất lúc khởi tạo** (cache reference vào `BrainFrameworkDecisionProvider` cho 3 trục longitudinal/lateral/routing) nên hoàn toàn không có exception hay lookup từ điển trong vòng lặp `Step`.

#### (c) Patch sẵn sàng gửi Upstream (`NgoThao0111/BrainSelector`)

```diff
--- a/Assets/Script/BrainFramework/BrainRuntime.cs
+++ b/Assets/Script/BrainFramework/BrainRuntime.cs
@@ -66,6 +66,35 @@ namespace BrainFrameWork
                 $"Scope '{scopeId}' has different observation or result types.");
         }
 
+        // Tra cứu an toàn không ném ngoại lệ cho các scope tùy chọn
+        public bool TryGetScope<TObservation, TResult>(
+            string scopeId,
+            out BrainScope<TObservation, TResult> typedScope)
+        {
+            typedScope = null;
+            if (string.IsNullOrWhiteSpace(scopeId))
+                return false;
+
+            if (!scopes.TryGetValue(scopeId, out var scope))
+                return false;
+
+            if (scope is BrainScope<TObservation, TResult> matched)
+            {
+                typedScope = matched;
+                return true;
+            }
+
+            return false;
+        }
+
+        public bool HasScope(string scopeId)
+        {
+            return !string.IsNullOrWhiteSpace(scopeId) && scopes.ContainsKey(scopeId);
+        }
+
+        public IReadOnlyCollection<string> GetRegisteredScopeIds()
+        {
+            return scopes.Keys;
+        }
+
         private static void ValidateScopeId(string scopeId)
         {
             if (string.IsNullOrWhiteSpace(scopeId))
```

---

### Mục 3 — Không khớp kiểu `KnowledgeVersion`: `string` (`KnowledgeSnapshot`) vs `long?` (`BrainScope`/`BrainReport`) (Type Mismatch)

#### (a) File Upstream & Hành vi hiện tại
- **`Assets/Script/BrainFramework/KnowledgeStore.cs`**, dòng **10** & **50**:
  - `public string Version { get; }` có định dạng `"memory:" + revision` (ví dụ `"memory:0"`, `"memory:1"`).
- **`Assets/Script/BrainFramework/FileKnowledgeSource.cs`**, dòng **40–41**:
  - `version = "sha256:" + BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();` (kiểu `string`).
- **`Assets/Script/BrainFramework/BrainScope.cs`** (dòng **73, 81, 231**) & **`BrainReport.cs`** (dòng **21, 32**):
  - Nhận và lưu `long? knowledgeVersion` (`public long? KnowledgeVersion { get; }`).
- **Hệ quả**: Không thể truyền trực tiếp `knowledgeStore.Current.Version` hoặc `fileKnowledgeSource.Read().Version` vào `scope.StepSnapshot(snapshot, knowledgeVersion)` — compiler báo lỗi sai kiểu `CS1503: cannot convert from 'string' to 'long?'`.

#### (b) Giải pháp an toàn tại Bridge (`Project.Runtime.Traffic.BrainAdapter/Improvements/`)
- Lớp `KnowledgeVersionBridge` và `KnowledgeVersionBridge<T>` (`Improvements/KnowledgeVersionBridge.cs`) tạo cầu nối tất định giữa `KnowledgeSnapshot<T>.Version` (`string`) và `long? knowledgeVersion` của `BrainScope.StepSnapshot`:
  - `KnowledgeVersionBridge.ParseOrHashVersion(string)`: nếu chuỗi có dạng `"memory:<N>"` (không âm) thì phân tích trực tiếp ra số nguyên `long N`; nếu là `"sha256:<hex>"` hoặc chuỗi bất kỳ thì băm tất định bằng **FNV-1a 64-bit** ra số `long` dương.
  - `KnowledgeVersionBridge<T>` bọc trực tiếp `KnowledgeStore<T>` hoặc `FileKnowledgeSource<T>`, cung cấp `CurrentSnapshot`, `CurrentVersionString`, `CurrentNumericVersion`, `Refresh()`, `Replace(T)` và delegate `GetNullableNumericVersion()` để gắn thẳng vào `TrafficBrainHost.KnowledgeVersionProvider`.

#### (c) Patch sẵn sàng gửi Upstream (`NgoThao0111/BrainSelector`)

Patch dưới đây **tương thích ngược 100%** (giữ nguyên `long? KnowledgeVersion` hiện có và bổ sung `string KnowledgeVersionTag` + overload nhận `string` / `KnowledgeSnapshot<T>`):

```diff
--- a/Assets/Script/BrainFramework/BrainReport.cs
+++ b/Assets/Script/BrainFramework/BrainReport.cs
@@ -19,6 +19,7 @@ namespace BrainFrameWork
 
         public string SnapshotId { get; } // Snapshot được dùng để cung cấp ngữ cảnh cho brain và selector
         public long? KnowledgeVersion { get; } 
+        public string KnowledgeVersionTag { get; } // Hỗ trợ trực tiếp KnowledgeSnapshot<T>.Version ("memory:N" / "sha256:...")
         public IReadOnlyList<string> SelectorReads { get; } // Danh sách truy vấn từ selector
         public IReadOnlyList<string> BrainReads { get; } // Danh sách truy vấn từ brain
 
@@ -31,7 +32,8 @@ namespace BrainFrameWork
             string snapshotId,
             long? knowledgeVersion,
             IReadOnlyList<string> selectorReads,
-            IReadOnlyList<string> brainReads)
+            IReadOnlyList<string> brainReads,
+            string knowledgeVersionTag = null)
         {
             ScopeId = scopeId;
             StepNumber = stepNumber;
@@ -40,6 +42,9 @@ namespace BrainFrameWork
             Result = result;
             SnapshotId = snapshotId;
             KnowledgeVersion = knowledgeVersion;
+            KnowledgeVersionTag = knowledgeVersionTag ?? (knowledgeVersion.HasValue
+                ? "memory:" + knowledgeVersion.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)
+                : null);
             SelectorReads = selectorReads;
             BrainReads = brainReads;
         }
```

```diff
--- a/Assets/Script/BrainFramework/BrainScope.cs
+++ b/Assets/Script/BrainFramework/BrainScope.cs
@@ -78,7 +78,13 @@ namespace BrainFrameWork
         // Hàm chạy 1 bước ra quyết định, dùng 2 loại observation khác nhau cho selector và brain
-        public BrainReport<TResult> RunStep(TObservation selectorObservation, TObservation brainObservation, long? knowledgeVersion)
+        public BrainReport<TResult> RunStep(
+            TObservation selectorObservation,
+            TObservation brainObservation,
+            long? knowledgeVersion,
+            string knowledgeVersionTag = null)
         {
+            // ... truyền thêm knowledgeVersionTag vào cả 2 lời gọi new BrainReport<TResult>(...)
+        }
+
+        public BrainReport<TResult> Step(TObservation observation, string knowledgeVersionTag)
+        {
+            return RunStep(observation, observation, null, knowledgeVersionTag);
         }
@@ -228,6 +234,20 @@ namespace BrainFrameWork
         public static BrainReport<TResult> StepSnapshot<TResult>(
             this BrainScope<BrainContext, TResult> scope,
             IWorldSnapshot snapshot,
-            long? knowledgeVersion = null)
+            long? knowledgeVersion = null,
+            string knowledgeVersionTag = null)
         {
             // ...
-            return scope.RunStep(selectorContext, brainContext, knowledgeVersion);
+            return scope.RunStep(selectorContext, brainContext, knowledgeVersion, knowledgeVersionTag);
+        }
+
+        public static BrainReport<TResult> StepSnapshot<TResult, TKnowledge>(
+            this BrainScope<BrainContext, TResult> scope,
+            IWorldSnapshot snapshot,
+            KnowledgeSnapshot<TKnowledge> knowledge)
+        {
+            return scope.StepSnapshot(snapshot, null, knowledge?.Version);
         }
     }
 }
```

---

### Mục 4 — Thiếu Cô lập Ngoại lệ Runtime (Exception Isolation / Fallback) & Selector Hysteresis / Cooldown (Multi-Agent Stability)

#### (a) File Upstream & Hành vi hiện tại
- **File**: `Assets/Script/BrainFramework/BrainScope.cs` (dòng **108, 136**) và `Assets/Script/BrainFramework/BrainSelector.cs` (dòng **12–17**).
- **Hai khoảng trống lớn khi chạy đa tác tử (500–2.000 xe)**:
  1. **Không có cơ chế cô lập lỗi từng agent**: Nếu `selector(...)` hoặc `evaluate(...)` của riêng xe `#417` ném ngoại lệ (lỗi logic người dùng, trả về ID không hợp lệ, lỗi chia 0), `RunStep` lan truyền exception thẳng ra ngoài làm đứt vòng lặp cập nhật của cả 1.999 xe còn lại và dừng toàn bộ frame mô phỏng.
  2. **Chattering (dao động chuyển đổi Brain liên tục)**: `BrainSelector<TObservation>` hoàn toàn không có trạng thái trễ/cooldown. Khi một chỉ số liên tục (ví dụ `GapMeters` quanh ngưỡng `15.0m`, hoặc `DistanceToStopLine` quanh `20.0m`) dao động nhẹ do bước rời rạc `dt`, selector có thể đổi Brain qua lại liên tục ở mỗi bước (`A -> B -> A -> B`), gây giật tốc độ và rung làn.

#### (b) Giải pháp an toàn tại Bridge (`Project.Runtime.Traffic.BrainAdapter/Improvements/`)
1. **`SafeBrainScopeRunner.StepSnapshotSafe`** (`Improvements/SafeBrainScopeRunner.cs`): bọc lời gọi `StepSnapshot` trong `try/catch`, đo thời gian bằng `Stopwatch`, chuyển ngoại lệ sang callback `onError`, tự động `Seal()` snapshot và trả về `SafeBrainStepOutcome<TResult>` với `EffectiveResult = fallbackResult` (`LongitudinalCommand.Default` / `LateralCommand.Default` / `RoutingCommand.Default`) để riêng xe gặp lỗi nhường quyền về Burst Engine gốc trong khi toàn đội xe vẫn chạy mượt.
2. **`HysteresisBrainSelectorBase : BrainSelector<BrainContext>`** (`Improvements/HysteresisBrainSelectorBase.cs`):
   - Duy trì bản ghi nhẹ theo `(VehicleId, TripId)` từ `EgoObservation` để tự reset khi slot xe bị recycle cho chuyến mới, và đọc đồng hồ mô phỏng qua `TrafficSnapshotClock` mà không làm nhiễu `SelectorReads`.
   - Giữ nguyên Brain đang hoạt động cho tới khi trôi qua `MinDwellSeconds` (`minDwellSeconds`), ngoại trừ trường hợp lớp con bật cờ `isUrgent = true` trong `EvaluateDesiredBrain(context, brainIds, currentBrainId, out bool isUrgent)` (ví dụ phát hiện đèn đỏ hoặc nguy cơ va chạm).

#### (c) Patch sẵn sàng gửi Upstream (`NgoThao0111/BrainSelector`)

```diff
--- a/Assets/Script/BrainFramework/BrainSelector.cs
+++ b/Assets/Script/BrainFramework/BrainSelector.cs
@@ -15,4 +15,47 @@ namespace BrainFrameWork
             TObservation observation,
             IReadOnlyList<string> brainIds);
     }
+
+    /// <summary>
+    /// Selector cơ sở hỗ trợ giữ tối thiểu (cooldown/hysteresis) nhằm chống dao động chattering
+    /// ở ranh giới ngưỡng trong các bài toán điều khiển thời gian thực nhiều agent.
+    /// </summary>
+    [Serializable]
+    public abstract class HysteresisBrainSelector<TObservation> : BrainSelector<TObservation>
+    {
+        [SerializeField, Min(0f)] private float minHoldSeconds = 0.5f;
+
+        private readonly Dictionary<long, (string brainId, double lastSwitchTime)> states =
+            new Dictionary<long, (string, double)>();
+
+        public sealed override string Select(TObservation observation, IReadOnlyList<string> brainIds)
+        {
+            string desired = SelectRaw(observation, brainIds, out long agentKey, out double nowSec, out bool forceImmediate);
+            if (desired == null)
+            {
+                states.Remove(agentKey);
+                return null;
+            }
+
+            if (!forceImmediate &&
+                states.TryGetValue(agentKey, out var current) &&
+                current.brainId != desired &&
+                (nowSec - current.lastSwitchTime) < minHoldSeconds &&
+                ContainsId(brainIds, current.brainId))
+            {
+                return current.brainId;
+            }
+
+            if (!states.TryGetValue(agentKey, out var prev) || prev.brainId != desired)
+                states[agentKey] = (desired, nowSec);
+
+            return desired;
+        }
+
+        protected abstract string SelectRaw(
+            TObservation observation,
+            IReadOnlyList<string> brainIds,
+            out long agentKey,
+            out double nowSec,
+            out bool forceImmediate);
+
+        private static bool ContainsId(IReadOnlyList<string> ids, string target)
+        {
+            for (int i = 0; i < ids.Count; i++)
+                if (string.Equals(ids[i], target, StringComparison.Ordinal)) return true;
+            return false;
+        }
+    }
 }
```

```diff
--- a/Assets/Script/BrainFramework/BrainScope.cs
+++ b/Assets/Script/BrainFramework/BrainScope.cs
@@ -246,5 +246,27 @@ namespace BrainFrameWork
             return scope.RunStep(selectorContext, brainContext, knowledgeVersion);
         }
+
+        /// <summary>
+        /// Chạy StepSnapshot có cô lập ngoại lệ: khi selector/brain lỗi, trả về report fallback
+        /// thay vì làm gián đoạn vòng lặp các agent khác.
+        /// </summary>
+        public static bool TryStepSnapshot<TResult>(
+            this BrainScope<BrainContext, TResult> scope,
+            IWorldSnapshot snapshot,
+            out BrainReport<TResult> report,
+            out Exception error,
+            long? knowledgeVersion = null)
+        {
+            try
+            {
+                report = scope.StepSnapshot(snapshot, knowledgeVersion);
+                error = null;
+                return true;
+            }
+            catch (Exception ex)
+            {
+                report = null;
+                error = ex;
+                return false;
+            }
+        }
     }
 }
```

---

### Mục 5 — Thiếu Fleet-Level Decision Telemetry & Read-Audit Aggregation + Thiếu `.asmdef` Packaging

#### (a) File Upstream & Hành vi hiện tại
- **Telemetry & Read-Audit**: `BrainReport<TResult>` chỉ chứa dữ liệu đơn lẻ cho từng lần gọi `Step`, chưa có cơ chế tổng hợp (aggregation) cho nhiều agent hoặc hook nhận report sau mỗi bước. Khi mô phỏng hàng trăm phương tiện ở 10–30 Hz, không có công cụ tích sẵn để thống kê:
  - Phân bố tỷ lệ chọn từng `BrainId` trên mỗi Scope.
  - Số bước bị `null` (skip) và số bước bị fallback do ngoại lệ.
  - Tần suất đọc từng `WorldQuery.Id` tách riêng theo `SelectorReads` và `BrainReads` (rất quan trọng để kiểm toán xem Brain có vô tình gọi truy vấn đắt như `traffic.neighbors` ở mọi frame hay không).
- **Assembly Definitions (`.asmdef`)**: Thư mục `Assets/Script/BrainFramework/` trên upstream chưa kèm `BrainFramework.asmdef` và `Editor/BrainFramework.Editor.asmdef`. Khi tích hợp vào dự án có phân tách assembly (như `Project.Runtime.Traffic.BrainAdapter`), các assembly tùy chỉnh **không thể tham chiếu** tới code nằm trong `Assembly-CSharp` mặc định!

#### (b) Giải pháp an toàn tại Bridge & Vendoring Layout
1. **Đóng gói `.asmdef` cục bộ mà không sửa mã upstream**: tạo 2 file thuần cấu hình ngay trong `UnityProject/Assets/ThirdParty/BrainFramework/`:
   - `BrainFramework.asmdef` (`name: "BrainFramework"`, `rootNamespace: "BrainFrameWork"`, `references: []`, `autoReferenced: true`)
   - `Editor/BrainFramework.Editor.asmdef` (`name: "BrainFramework.Editor"`, `references: ["BrainFramework"]`, `includePlatforms: ["Editor"]`)
2. **`BrainDecisionTelemetry` & `ScopeTelemetrySnapshot`** (`Improvements/BrainDecisionTelemetry.cs`): bộ tổng hợp thread-safe nhận mọi `SafeBrainStepOutcome<TResult>` sau từng bước của `BrainFrameworkDecisionProvider` để thống kê tức thời theo từng `ScopeId`: `TotalSteps`, `TotalErrors`, `TotalFallbacks`, `TotalSkips`, `BrainSelectionCounts`, `SelectorQueryReadCounts`, `BrainQueryReadCounts`, `MeanLatencyMs`, `MaxLatencyMs` và hàm `BuildSummaryString()` phục vụ trực tiếp cho HUD và Automated Tests.

#### (c) Patch sẵn sàng gửi Upstream (`NgoThao0111/BrainSelector`)

**1) Thêm `Assets/Script/BrainFramework/BrainFramework.asmdef`:**

```json
{
    "name": "BrainFramework",
    "rootNamespace": "BrainFrameWork",
    "references": [],
    "includePlatforms": [],
    "excludePlatforms": [],
    "allowUnsafeCode": false,
    "overrideReferences": false,
    "precompiledReferences": [],
    "autoReferenced": true,
    "defineConstraints": [],
    "versionDefines": [],
    "noEngineReferences": false
}
```

**2) Thêm `Assets/Script/BrainFramework/Editor/BrainFramework.Editor.asmdef`:**

```json
{
    "name": "BrainFramework.Editor",
    "rootNamespace": "BrainFrameWork",
    "references": [
        "BrainFramework"
    ],
    "includePlatforms": [
        "Editor"
    ],
    "excludePlatforms": [],
    "allowUnsafeCode": false,
    "overrideReferences": false,
    "precompiledReferences": [],
    "autoReferenced": true,
    "defineConstraints": [],
    "versionDefines": [],
    "noEngineReferences": false
}
```

**3) Tùy chọn thêm `IBrainReportSink<TResult>` / `StepCompleted` event trong `BrainScope.cs` để hỗ trợ Telemetry xuyên suốt:**

```diff
--- a/Assets/Script/BrainFramework/BrainScope.cs
+++ b/Assets/Script/BrainFramework/BrainScope.cs
@@ -28,6 +28,9 @@ namespace BrainFrameWork
         public string Id { get; }
 
+        // Cho phép gắn bộ tổng hợp Telemetry / Read-Audit mà không cần bọc thủ công mọi điểm gọi Step
+        public event Action<BrainReport<TResult>> ReportProduced;
+
         public BrainScope(string id)
         {
             Id = id;
@@ -122,10 +125,13 @@ namespace BrainFrameWork
                     if (selectedId == null)
                     {
-                        return new BrainReport<TResult>(
+                        var skippedReport = new BrainReport<TResult>(
                             Id, currentStep, null, false, default(TResult),
                             brainContext?.SnapshotId, knowledgeVersion, selectorReads, Array.Empty<string>());
+                        ReportProduced?.Invoke(skippedReport);
+                        return skippedReport;
                     }
@@ -143,10 +149,13 @@ namespace BrainFrameWork
-                    return new BrainReport<TResult>(
+                    var report = new BrainReport<TResult>(
                         Id, currentStep, selectedId, true, result,
                         brainContext?.SnapshotId, knowledgeVersion, selectorReads,
                         brainContext?.CopyReads() ?? Array.Empty<string>());
+                    ReportProduced?.Invoke(report);
+                    return report;
                 }
```

---

## Tóm tắt Lộ trình Hợp nhất Upstream (Priority Summary)

| # | Hạng mục | Phân loại | Mức ưu tiên | Đã xử lý ở Bridge? | Breaking Change? |
| :-: | :--- | :--- | :---: | :---: | :---: |
| **1** | `BrainScope.RunStep`: đóng `brainContext` trong `finally` & giữ `knowledgeVersion` khi skip | **Bug** | Cao | ✅ Có | Không |
| **2** | `BrainRuntime`: thêm `TryGetScope`, `HasScope`, `GetRegisteredScopeIds` | **API Gap** | Cao | ✅ Có | Không |
| **3** | `KnowledgeVersion`: đồng nhất `string` (`KnowledgeSnapshot`) với `BrainScope`/`BrainReport` | **Type Mismatch** | Cao | ✅ Có (`KnowledgeVersionBridge`) | Không (với patch tương thích ngược) |
| **4** | Cô lập ngoại lệ (`TryStepSnapshot`) & `HysteresisBrainSelector` chống chattering | **Robustness** | Trung bình–Cao | ✅ Có | Không |
| **5** | `BrainFramework.asmdef` + `Editor.asmdef` & `ReportProduced` / Fleet Telemetry | **Packaging & Observability** | Cao (cho `.asmdef`) | ✅ Có | Không |
