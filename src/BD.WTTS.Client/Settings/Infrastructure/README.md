# Settings/Infrastructure —— BD.Common.Settings.V4 的分叉

本目录是 `ref/Common` 中 `BD.Common.Settings.V4` 的**本地分叉**，不是上游代码的副本。

## 为什么存在分叉

客户端引用的是 `BD.Common.Settings`（V3 工程 + 包），**不是** V4：

```xml
<!-- src/BD.WTTS.Client/BD.WTTS.Client.csproj -->
<ProjectReference Include="..\..\ref\Common\src\BD.Common.Settings\BD.Common.Settings.csproj" />
<PackageReference Include="BD.Common.Settings" />
```

但设置项属性（`SettingsProperty` / `SettingsStructProperty` / `ISettings`）需要 V4 的形态，
因此这部分源码被复制进本目录并持续在本地演进。

## 改动规则

1. **不得把客户端改为引用上游 V4**——会丢掉下面列出的全部本地修复，而且 `ref/` 子模块只读。
2. 本目录的每一处改动都要**同步回上游**（`ref/Common` 的 `src/BD.Common.Settings.V4`），
   否则下次同步上游时会再次丢失。同步补丁需要提交到子模块仓库，由维护者推送。
3. 收敛重复实现时**行为不得改变**：设置是核心，`CL05SettingsAndStartupTest` /
   `GeneralSettingsTest` / `QUAL33SettingsPropertyConvergenceTest` 必须保持通过。

## src 侧相对上游的差异

「修复」= 上游存在缺陷或未实现；「扩展」= 有意的 API/行为扩展；「重构」= 结构差异。

### 字典设置属性 `SettingsProperty<TKey, TValue, TDictionary, TSettings>`

| 差异 | src | 上游 | 性质 |
| --- | --- | --- | --- |
| `where TKey : notnull` | 有 | 无 | 修复：`IDictionary<TKey, TValue>` 要求键非空，缺约束会得到可空性警告且允许传 null |
| 索引器 getter | `value[key]` 外包 `try/catch`，缺键返回 `default!` | 直接 `value[key]`，缺键抛 `KeyNotFoundException` | 修复：读一个不存在的键不应让调用方崩 |
| 索引器 setter | `TryAdd` 失败后 `this.value[key] = value` 覆盖 | `this.value.Add(key, value)`，键已存在抛 `ArgumentException` | 修复：索引器赋值的语义就是覆盖 |
| `AddRange` 每项 | `try/catch`，失败回退到索引器覆盖 | 无保护 | 修复 |
| 静态 `TryAdd` 帮助方法 | `ConcurrentDictionary` 走自身的 `TryAdd`（[dotnet/runtime#30451](https://github.com/dotnet/runtime/issues/30451)） | 直接调用 `IDictionary<TKey, TValue>.TryAdd` | 修复 |
| `GetOrAdd(TKey, TValue)` | 有 | 无 | 扩展 |

### 集合设置属性 `SettingsProperty<TValue, TEnumerable, TSettings>`

| 差异 | src | 上游 | 性质 |
| --- | --- | --- | --- |
| `ICollection<TValue>.Count` | `value?.Count ?? 0` | `throw new NotImplementedException()` | 修复 |
| `ICollection<TValue>.IsReadOnly` | `value?.IsReadOnly ?? false` | `throw new NotImplementedException()` | 修复 |

### 引用类型设置属性 `SettingsProperty<TValue, TSettings>`

| 差异 | src | 上游 | 性质 |
| --- | --- | --- | --- |
| 属性访问器 | `SettingsPropertyAccessors` + `MethodInfo.CreateDelegate` | `Expression.Lambda(...).Compile()` | 修复：`Expression.Compile()` 依赖动态代码，Native AOT 下不可用 |
| `OnChange` 判定 | `CanOnChange`：按（设置类型, 属性名）记录保存状态，容忍保存后收到的两次文件监听事件 | `ISettings.SaveStatus[typeof(TSettings)]` | 修复：保存后第二次文件监听事件会把刚写入的值回滚 |
| 写入 / 读取临界区 | `SetValue` / `RaiseValueChanged` / `Reset` 都在 `lock (GetSynchronizationRoot<TSettings>())` 内 | 无锁 | 修复：并发读写设置会互相覆盖 |
| `GetActualValue()` | `string` 为 null 或空白时读 `Default`；其它类型 `value ?? Default` | `value ?? Default` | 扩展：空字符串回退到默认值 |
| `SetModelValue()` | `string` 为空白时写 `null` | 无 | 扩展 |
| `Default` | `{ get; set; }` | `{ get; }` | 扩展 |
| `Reset` | `Reset(bool save = true)` | `Reset()` | 扩展 |
| `where TSettings : new()` | 有 | 无 | 约束 |

### 值类型设置属性 `SettingsStructPropertyBase<TValue, TSettings>` / `SettingsStructProperty<,>`

| 差异 | src | 上游 | 性质 |
| --- | --- | --- | --- |
| 基类 | `SettingsPropertyBase<TValue>`（非可空） | `SettingsPropertyBase<TValue?>`（`Nullable<TValue>`） | 重构：src 不允许值类型设置为 null，`Default` 与 `Value` 都是 `TValue` |
| 访问器 / 同步根 / `CanOnChange` / `Reset(bool)` | 同引用类型分支 | 访问器用 `Expression.Lambda(...).Compile()`；`OnChange` 用 `ISettings.SaveStatus[typeof(TSettings)]`；无同步根；`Reset()` | 修复 |

### `Abstractions/SettingsPropertyBase.cs`

| 差异 | src | 上游 | 性质 |
| --- | --- | --- | --- |
| `GetSynchronizationRoot<TSettings>()` | 有 | 无 | 修复：设置读写的串行化根 |
| `SetProperties` / `CanOnChange` / `SetSaveStatus` / `SettingsProperties` / `SaveNameStatus` | 有（配 `settingsStateLock`） | 无 | 修复：保存状态跟踪 |
| `value` 字段 | 下沉到 `SettingsPropertyBase<TValue>` | 各派生类各自持有 | 重构 |
| `OnValueChanged` | 外层 `try/catch` + `Log.Error` | 无保护 | 修复：`async void` 未捕获异常会终止进程 |
| `INotifyPropertyChanged.PropertyChanged` add/remove | 引用计数 | `add` 直接 `_handlers[value] = handler`，同一处理器重复订阅抛异常 | 修复 |
| `Default` / `Reset` | `{ get; set; }` / `Reset(bool save = true)` | `{ get; }` / `Reset()` | 扩展 |

### `Abstractions/ISettings.cs`

| 差异 | src | 上游 | 性质 |
| --- | --- | --- | --- |
| `TrySave` | `Register<TSettings>()` + `registrations` 字典直接调委托 | `TrySaveMethod.MakeGenericMethod(type).Invoke(...)` | 修复：反射在 Native AOT 下不可用 |
| `GetFilePath` / `DirectoryExists` | 按类型缓存，可传 `appDataDirectory` | 每次拼接，目录固定 | 修复 + 可测试性 |
| `ISettings<TSettings>.Load` | 返回 `IOptionsMonitor<TSettings>`，用 `PhysicalFileProvider` + `ChangeToken.OnChange` | 走 `IConfiguration` + `services.Configure<T>` | 重构 |
| 损坏的配置 | 备份为 `.json.load.bak` 后用默认值继续，并返回 `isInvalid` | 反序列化失败直接抛出 | 修复：损坏的配置不应让应用无法启动 |
| `TrySave_____` 落盘 | 写临时文件 + `File.Move(overwrite: true)`，备份 `.save.bak` | `OpenOrCreate` 原地写，备份 `.bak` | 修复：写失败会截断配置文件 |
| `Deserialize` | `JsonDocument` 只取命名节点 | 走 Configuration 绑定 | 修复：裁剪/AOT 安全 |
| `GetDefaultOptions` | 源生成枚举转换器 + `UnsafeRelaxedJsonEscaping` | `JsonStringEnumConverter` | 修复：反射转换器在 AOT 下不可用 |
| `OnChange` 过滤 | 忽略「与 `new TSettings()` 序列化后相同」的配置 | 无 | 修复：避免无意义回写 |
| 异常处理 | `Startup.GlobalExceptionHandler.Handler` | `ISettings.ExceptionHandler` 可注入 | 重构 |

### 上游有、本目录没有

| 文件 | 说明 |
| --- | --- |
| `SettingsV4GenerationAttribute.cs` | 客户端不使用 V4 源生成器 |

### 本目录有、上游没有

| 文件 | 说明 |
| --- | --- |
| `Abstractions/SettingsPropertyAccessors.cs` | AOT 安全的属性访问器缓存（按设置类型 + 属性名只创建一次委托） |
| `Abstractions/SettingsPropertyCore.cs` | 引用类型与值类型设置属性的共享实现（构造 / `OnChange` / `SetValue` / `Save` / `RaiseValueChanged` / `Reset` / `ToString` / `Dispose`） |
