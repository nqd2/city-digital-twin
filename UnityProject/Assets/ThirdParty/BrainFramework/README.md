# Brain Framework

Brain Framework chạy một bước ra quyết định từ dữ liệu đầu vào (`TObservation`) và trả về `BrainReport<TResult>`. Component điều khiển gọi scope, đọc kết quả và áp dụng lệnh lên scene.

| Thành phần | Vai trò |
| --- | --- |
| `BrainRuntime` | Đăng ký scope đã cấu hình trong Inspector ở `Awake` và tra cứu scope theo ID. |
| `ConfiguredBrainScope<TObservation, TResult>` | Khai báo cặp kiểu đầu vào và kết quả cho cấu hình Inspector. |
| `BrainScope<TObservation, TResult>` | Quản lý các brain đã đăng ký, gọi selector rồi chạy brain được chọn. |
| `BrainSelector<TObservation>` | Chọn ID từ danh sách `brainIds`. Trả về `null` để bỏ qua bước. |
| `Brain<TObservation, TResult>` | Tính và trả về kết quả trong `Evaluate`. |

## Template Scope, Selector và Brain

Ví dụ dưới đây dùng `float` làm khoảng cách đầu vào và `bool` làm lệnh di chuyển. Đặt các lớp trong thư mục script runtime của gameplay.

```csharp
using System;
using System.Collections.Generic;
using BrainFrameWork;
using UnityEngine;

[Serializable]
public sealed class PatrolScope : ConfiguredBrainScope<float, bool>
{
}

[Serializable]
public sealed class PatrolSelector : BrainSelector<float>
{
    [SerializeField, Min(0f)] private float stopDistance = 2f;

    public override string Select(float distance, IReadOnlyList<string> brainIds)
    {
        string desiredId = distance <= stopDistance ? "stop" : "move";
        foreach (string id in brainIds)
        {
            if (id == desiredId)
                return id;
        }

        return null;
    }
}

[Serializable]
public sealed class PatrolBrain : Brain<float, bool>
{
    [SerializeField] private bool shouldMove;

    public override bool Evaluate(float distance) => shouldMove;
}
```

Các phần trong template có tác dụng như sau:
- `[Serializable]` cho phép Unity lưu cấu hình của từng lớp trong `BrainRuntime`. `PatrolScope` kế thừa `ConfiguredBrainScope<float, bool>` để khai báo đầu vào là khoảng cách và kết quả là quyết định di chuyển.
- `PatrolSelector` nhận khoảng cách và danh sách ID brain đã đăng ký. `stopDistance` được cấu hình trong Inspector, với giá trị tối thiểu là 0. `Select` chọn `stop` khi khoảng cách đủ gần và `move` trong trường hợp còn lại. Vòng lặp xác nhận ID đã được đăng ký, sau đó trả về ID đó hoặc `null` nếu không tìm thấy.
- `PatrolBrain` lưu `shouldMove` trong Inspector. `Evaluate` được scope gọi sau khi selector chọn brain, rồi trả về giá trị này. Tham số `distance` có thể được dùng để tính kết quả trong các brain khác.

Cách cài đặt trong Unity Editor:
1. Thêm `BrainRuntime` vào GameObject. Trong Inspector, chọn **Add Scope**, chọn kiểu `PatrolScope` và đặt ID là `patrol`.
2. Chọn **Add Brain** hai lần và dùng `PatrolBrain` cho cả hai. Đặt ID và giá trị **Should Move** lần lượt là `move` / bật và `stop` / tắt.
3. Chọn `PatrolSelector` cho trường **Selector** và đặt **Stop Distance**. Scope cần ít nhất một brain. Khi có nhiều brain, phải cấu hình selector. Khi có đúng một brain, có thể để selector là **None**.

Cách tích hợp vào project:
- Lấy scope trong `Start`, sau khi `BrainRuntime.Awake` hoàn tất, rồi gọi `Step` với khoảng cách đo được trong vòng lặp gameplay (có thể lồng vào trong code Monobehaviour hiện tại)
- Ví dụ: Trong file `PatrolController.cs` gắn cùng GameObject với `BrainRuntime`

```csharp
using BrainFrameWork;
using UnityEngine;

[RequireComponent(typeof(BrainRuntime))]
public sealed class PatrolController : MonoBehaviour
{
    [SerializeField] private Transform target;
    [SerializeField] private float speed = 2f;

    private BrainScope<float, bool> scope;

    private void Start()
    {
        var runtime = GetComponent<BrainRuntime>();
        scope = runtime.GetScope<float, bool>("patrol");
    }

    private void Update()
    {
        if (target == null)
            return;

        float distance = Vector3.Distance(transform.position, target.position);
        BrainReport<bool> report = scope.Step(distance);
        if (report.HasResult && report.Result)
        {
            transform.position = Vector3.MoveTowards(
                transform.position, target.position, speed * Time.deltaTime);
        }
    }
}
```

`Start` lấy runtime trên cùng GameObject và tìm scope đã được runtime đăng ký trong `Awake`. `Update` đo khoảng cách mỗi frame, gọi `Step` và di chuyển về mục tiêu khi brain trả về `true`. Với điều khiển vật lý bằng `Rigidbody`, thu thập dữ liệu, gọi scope và áp dụng kết quả trong `FixedUpdate`, như ví dụ `LevelKVehicle`.

`HasResult == true` với `Result == false` là lệnh dừng. `HasResult == false` nghĩa là selector đã bỏ qua bước. ID phân biệt chữ hoa và chữ thường. Scope ID phải duy nhất trong mỗi runtime, brain ID phải duy nhất trong mỗi scope, và kiểu truyền vào `GetScope` phải khớp với cấu hình.

### Đăng ký bằng code

Trong trường hợp không muốn cấu hình trong Unity Editor mà trong code, tạo scope một lần trên runtime rồi đăng ký evaluator và selector bằng delegate. Chú ý dùng một ID chưa có trong runtime.

```csharp
var scope = runtime.CreateScope<float, bool>("patrol-code");
scope.RegisterBrain("move", distance => true);
scope.RegisterBrain("stop", distance => false);
scope.RegisterSelector((distance, ids) => distance <= 2f ? "stop" : "move");

BrainReport<bool> report = scope.Step(3f);
```

Đặt phần tạo và đăng ký trong `Start` của component có tham chiếu đến `BrainRuntime`, rồi lưu scope vào một field để gọi `Step` ở `Update` hoặc `FixedUpdate`. Đoạn `Step(3f)` chỉ minh họa một lần chạy với đầu vào cố định. `RegisterBrain` gắn ID với hàm tính kết quả, còn `RegisterSelector` gắn hàm chọn ID. Selector trong ví dụ này luôn trả về một trong hai ID đã đăng ký.

## Dùng Brain Snapshot

Dùng snapshot khi selector và brain cần đọc cùng một ảnh chụp trạng thái thế giới hoặc khi cần truy vết dữ liệu đã đọc trong từng bước. Component điều khiển thu thập dữ liệu từ scene trước khi gọi scope. Snapshot giữ giá trị tại thời điểm thu thập. Với danh sách hoặc đối tượng mutable, sao chép dữ liệu cần dùng khi tạo snapshot.

1. Đổi kiểu observation của scope, selector và brain thành `BrainContext`. Trong ví dụ, ba lớp cơ sở trở thành `ConfiguredBrainScope<BrainContext, bool>`, `BrainSelector<BrainContext>` và `Brain<BrainContext, bool>`.
2. Khai báo các `WorldQuery<T>` dùng chung. Triển khai `IWorldSnapshot` để trả về dữ liệu cho từng query. Template dưới đây so khớp instance của query nên nơi đọc cần dùng lại `PatrolQueries.Distance`.
3. Đổi chữ ký thành `Select(BrainContext context, IReadOnlyList<string> brainIds)` và `Evaluate(BrainContext context)`. Trong selector, lấy `float distance = context.Read(PatrolQueries.Distance);` trước khi chọn ID. Brain chỉ cần gọi `context.Read(...)` cho dữ liệu mà `Evaluate` thực sự sử dụng.
4. Tra cứu bằng `runtime.GetScope<BrainContext, bool>("patrol")`, rồi gọi `StepSnapshot` với snapshot vừa thu thập.

```csharp
using System;
using BrainFrameWork;

public static class PatrolQueries
{
    public static readonly WorldQuery<float> Distance =
        new WorldQuery<float>("patrol.distance");
}

public sealed class PatrolSnapshot : IWorldSnapshot
{
    private readonly float distance;

    public string Id { get; }

    public PatrolSnapshot(string id, float distance)
    {
        Id = id;
        this.distance = distance;
    }

    public T Read<T>(WorldQuery<T> query)
    {
        if (ReferenceEquals(query, PatrolQueries.Distance))
            return (T)(object)distance;

        throw new ArgumentException($"Unknown patrol query '{query.Id}'.", nameof(query));
    }
}
```

`PatrolQueries.Distance` tạo một query có ID dùng để ghi nhận trong report và kiểu kết quả là `float`. Constructor của `PatrolSnapshot` lưu ID cùng giá trị khoảng cách đã thu thập. `Read<T>` đối chiếu query với instance đã khai báo, trả về giá trị tương ứng và báo lỗi nếu query chưa được hỗ trợ. Khi thêm dữ liệu mới, khai báo query, lưu dữ liệu trong snapshot và bổ sung nhánh xử lý trong `Read<T>`.

Trong `PatrolController`, đổi kiểu field `scope` thành `BrainScope<BrainContext, bool>`, đổi lời gọi trong `Start` thành `runtime.GetScope<BrainContext, bool>("patrol")` và thêm field `private long snapshotNumber;`. Sau khi đã cập nhật các lớp scope, selector và brain như các bước trên, thay đoạn gọi `Step(distance)` trong `Update` bằng đoạn sau, ngay sau dòng tính `distance`.

```csharp
var snapshot = new PatrolSnapshot($"patrol-{++snapshotNumber}", distance);
BrainReport<bool> report = scope.StepSnapshot(snapshot);
if (report.HasResult && report.Result)
{
    transform.position = Vector3.MoveTowards(
        transform.position, target.position, speed * Time.deltaTime);
}
```

`snapshotNumber` tạo ID khác nhau giữa các bước của component. `StepSnapshot` chuyển snapshot qua selector và brain, sau đó controller áp dụng kết quả theo cùng cách như ví dụ `Step`.

- `StepSnapshot` yêu cầu `snapshot.Id` có giá trị và tạo hai `BrainContext` riêng từ cùng snapshot. Gọi `Read` trong `Select` hoặc `Evaluate` vì context của mỗi pha hết hiệu lực khi callback tương ứng kết thúc.
- Xem `SnapshotId`, `SelectorReads` và `BrainReads` trong report để biết snapshot và các ID query đã đọc thành công. Với template trên, `SelectorReads` chứa `patrol.distance`. `BrainReads` rỗng vì brain chỉ dùng cấu hình `shouldMove`.
- Nếu dữ liệu được thu thập theo phiên bản, truyền thêm `knowledgeVersion` vào `StepSnapshot` để lưu phiên bản trong report khi có kết quả.

## Tra cứu API

| API | Cách dùng |
| --- | --- |
| `BrainRuntime.CreateScope<TObservation, TResult>(scopeId)` | Tạo và đăng ký scope trong runtime. ID rỗng hoặc trùng gây lỗi. |
| `BrainRuntime.GetScope<TObservation, TResult>(scopeId)` | Lấy scope đã đăng ký. Báo lỗi nếu ID không tồn tại hoặc cặp kiểu không khớp. |
| `scope.RegisterBrain(id, evaluate)` | Đăng ký delegate nhận observation và trả về kết quả. Có overload nhận instance `Brain<TObservation, TResult>` với ID đã cấu hình. |
| `scope.RegisterSelector(select)` | Đăng ký hoặc thay selector bằng delegate nhận observation và danh sách brain ID. ID được trả về phải tồn tại, hoặc trả `null` để bỏ qua bước. |
| `scope.Step(observation, knowledgeVersion)` | Chạy selector rồi brain với cùng observation. `knowledgeVersion` là tham số tùy chọn. |
| `scope.RunStep(selectorObservation, brainObservation, knowledgeVersion)` | Chạy với hai giá trị observation riêng, cùng kiểu `TObservation`, cho selector và brain. |
| `scope.StepSnapshot(snapshot, knowledgeVersion)` | Extension dành cho scope có observation là `BrainContext`. Tạo context riêng cho mỗi pha và ghi lại các query đã đọc. |
| `context.Read(query)` | Đọc giá trị có kiểu của `WorldQuery<T>` từ snapshot và ghi ID sau khi đọc thành công. |
| `BrainReport<TResult>` | Chứa `ScopeId`, `StepNumber`, `BrainId`, `HasResult`, `Result`, `SnapshotId`, `KnowledgeVersion`, `SelectorReads` và `BrainReads`. Kiểm tra `HasResult` trước khi dùng `Result`. |

`Step` với cùng một `BrainContext` sẽ đóng context sau pha selector, vì vậy dùng `StepSnapshot` để selector và brain có context riêng. Nếu không có brain, scope báo lỗi. Nếu có nhiều brain mà chưa đăng ký selector, scope cũng báo lỗi. Không đăng ký brain hoặc selector trong khi scope đang chạy một bước.

## Ví dụ trong dự án

- [LevelKScope.cs](../Demo/Level-K/LevelKScope.cs), [LevelKSelector.cs](../Demo/Level-K/LevelKSelector.cs) và [Level0Brain.cs](../Demo/Level-K/Level0Brain.cs) minh họa cấu hình scope và hai callback dùng `BrainContext`.
- [TrafficSnapshot.cs](../Demo/TrafficSnapshot.cs) định nghĩa các query và snapshot. [LevelKVehicle.cs](../Demo/Level-K/LevelKVehicle.cs) thu thập dữ liệu, gọi `StepSnapshot` trong `FixedUpdate` và áp dụng `TrafficCommand`.
