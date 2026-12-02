# Steam++ / Watt Toolkit 源码（src）

### Native AOT 界面约定

- 页面与弹窗使用编译绑定；内置导航直接引用页面类型或工厂，不从 `Tag`、类型名或反射动作创建页面。
- 运行、加载和空状态应互斥。异步按钮在执行期间禁用；长表单在有界视口内滚动，保留确认与返回入口。
- Native AOT 页面卸载时，停用回调延迟到视觉树遍历结束后执行；若视图模型已释放，不再处置旧的激活句柄。
- XAML 设计器只预览界面。下载页通过运行时视图模型访问 Steam，不要在 XAML 静态绑定里直接创建 Steam 服务。
- 修改这些交互后的验证方式**待补（TODO）**：仓库中没有 `tests/` 目录，此前文档写的 `tests/native-aot/run-import-and-asf.ps1` 并不存在。Native AOT 发布由 `build/publish-native.ps1` 负责，界面回归目前只能手工完成。

### 🏗️ 项目结构

以下为 `WattToolkit.slnx` 中 `src/` 下的工程；第三方库与子模块源码在 `ref/`，不在本目录内。

- `BD.WTTS.Client` **客户端核心**（服务、设置、仓储、启动流程）
- `BD.WTTS.Client.Avalonia` **Avalonia 视图层**（页面、控件、转换器）
- `BD.WTTS.Client.Avalonia.App` **桌面客户端启动项**（程序集名 `Steam++`）
- `BD.WTTS.Client.IPC` **主进程/子进程 IPC 契约与实现**
- `BD.WTTS.Client.AppHost` **框架依赖启动器**（多目标，含 net35/net40/net451）
- `BD.WTTS.Client.AppHost.Bridge` **Desktop Bridge / MSIX 打包用的 AppHost 变体**
- `BD.WTTS.Client.Plugins.*` **内置插件**
    - `Accelerator` / `Accelerator.ReverseProxy` **加速与反向代理**
    - `ArchiSteamFarmPlus` **ASF 集成**
    - `Authenticator` **令牌**
    - `GameAccount` **账号切换**
    - `GameList` **游戏列表**
    - `GameTools` **游戏工具**
    - `SteamIdleCard` **挂卡**
- `BD.WTTS.Client.Tools.*` **命令行工具**
    - `HostsTest` **hosts 文件可写性检测**
    - `OpenSourceLibraryList` **开源许可协议清单生成**
    - `Publish` **发布工具**
- `BD.WTTS.Client.Avalonia.Designer.HostApp` **XAML 设计器宿主**
- `BD.WTTS.UnitTest` **单元测试**
- `Avalonia.*` **Avalonia 框架分叉**（解决方案中归在 `Avalonia.Ref` 下）
- `BD.Avalonia8.Image2.Compat` **Avalonia 8 Image2 兼容层**
- `OSShuttingDownHelper` **共享项目（.shproj）**

### 🗂️ 命名空间/文件夹

**待补（TODO）**：本节原有内容描述的 `ST.*`、Xamarin/MAUI、WPF/WinUI、Android 等工程在仓库中均已不存在，
与现行 `BD.WTTS.*` 布局不符，已整体移除；目录与命名空间约定需要按当前代码重新整理。
