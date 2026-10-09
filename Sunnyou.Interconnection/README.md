# 4G互联互通模块接入说明

## 用途与边界

本目录是可以独立引用的 Windows 类库，不依赖 BTFX、WPF、患者数据库、相机 SDK 或现有日志库。当前目标框架为 .NET 10 Windows；旧版 .NET Framework 项目不能直接引用，需另做兼容评估。

依赖仅为 System.IO.Ports 和 System.Management。使用本机串口及 WMI 自动识别模组，部署仍需安装对应4G模组驱动。配置文件、软件激活、界面语言由宿主项目管理。

## 目录与引用

- Sunnyou.Interconnection：通信、组拆包、CRC、指令校验、本地授权存储和按次数控制。
- Sunnyou.Interconnection.Tests：独立自动化测试，不连接真实硬件，不依赖主程序。
- BTFX/Services/Implementations/FourGInterconnectionService.cs：当前项目的配置、日志、业务适配示例。
- samples/Interconnection.Sample：可编译的最小控制台示例，默认不连接硬件。

其他项目可复制本类库目录，通过 ProjectReference 引用对应 csproj。不要只复制生成的 DLL 而遗漏其 NuGet 运行依赖。通过 NuGet 分发时，可执行：

```powershell
dotnet pack Sunnyou.Interconnection/Sunnyou.Interconnection.csproj -c Release
```

当前版本为 0.1.0，仅供内部接入与联调，不代表已完成平台或硬件验收。

## 宿主接入流程

1. 读取本项目配置，构造 FourGOptions；Enabled 为功能总开关。类库不认识 HLHT 或 appsettings.json。
2. 传入独立、稳定、可写的授权状态文件绝对路径，以及可选 IFourGLog 日志实现。
3. 应用启动时创建一个 FourGClient 并调用 Start；一个进程保留一个实例，不要每次评估重新创建。
4. 在业务入口调用 TryBeginOperation，只有返回 IsAllowed=true 才开始。CanStartOperation 仅供展示，不能代替开始前的原子检查。
5. 正常成功时调用 CompleteOperation(true)，失败或取消调用 CompleteOperation(false)。每次允许开始的业务必须结束一次，不要多处重复结束。
6. 应用退出时 Dispose。状态属性可供宿主读取，界面刷新及中英文提示由宿主负责。

启动参数会生成快照，修改原 options 不会热更新。配置修改应重启应用。本版本每个实例只支持一个同时运行的业务，调用方需避免重复点击或并行开始。

拒绝原因 FourGAccessDenialReason 包括：ModuleOffline、PlatformOffline、DeviceLocked、AuthorizationStateUnavailable。不要直接把诊断日志用作用户提示文字，宿主按枚举映射语言资源。

## BTFX行为保持

BTFX 的 Data/Config/appsettings.json 根级 HLHT 映射到 Enabled。原有 fourG 串口参数和首次迁移字段仍然有效；运行授权文件仍为 Data/Interconnection/authorization-state.json，文件格式未变，无需迁移已有文件。

关闭总开关不连接串口、不执行4G限制、不扣次数，也不删除授权文件；重新启用执行现有重启规则。总开关是部署功能选择，不具备防篡改安全性。

## 当前固定规则及未完成功能

- 按次数授权，0表示无限；成功扣一次，失败/取消不扣。
- 授权控制开启时重启会清零锁定；停用时维持停用。该规则仍待业务方最终确认，不能当作所有产品的通用规则。
- 收到锁机命令时，若业务正在运行则拒绝锁机，不中断业务。
- 离线/平台连接无法确认时禁止新业务，但不限制宿主查看历史数据。
- 模组授时回复不代表云端在线。当前仍以90秒内有效平台指令作为临时通信证据，需要平台周期发送0x96或提供正式联网状态接口，否则实际联网也可能禁止开始。
- 实现0x88版本、0x91授时、0x92授权、0x94锁机、0x95停用授权、0x96查询本地状态。0x85有效帧仅作为通信证据，尚未实现报警上报处理。
- 0x93远程停止、业务开始/完成/取消上报、报警上报尚未实现。不要因提取成类库而认为这些能力已经可用。
- 时间授权、各产品业务编号、上传字段、离线放行政策等需后续按实际协议适配，本轮没有新增这些策略。

## 验证与交接

```powershell
dotnet test Sunnyou.Interconnection.Tests/Sunnyou.Interconnection.Tests.csproj
dotnet run --project samples/Interconnection.Sample/Interconnection.Sample.csproj
```

第二条默认以关闭状态运行，只验证接入与生命周期。真实联调必须确认串口、通道、状态路径、平台查询周期，以及重启锁机/次数规则；自动化测试通过不替代实机验收。
