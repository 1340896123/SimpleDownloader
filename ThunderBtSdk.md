# 本机迅雷 SDK 接入依据

本机 `SDK\DownloadSDK.dll` 是 x64 原生引擎，与 `Xunlei.Open.DlSdk` NuGet 的 ABI 不兼容。当前适配文件 SHA-256：`B75A3636565CA1846025408BB7C85FCCE208074C7C4D99D29779D36D773DF981`。生产代码校验此哈希，拒绝未经验证的替换版本。

使用 IDA Professional 9.3 / Hex-Rays，通过 `ida_batch_report.py` 和本次 `obj/thunder-sdk-analysis/inspect_abi.py` 核对导出和调用路径，保持原始 DLL 不变。下列布局同时经过本机运行验证：

| 接口 | 调用约定与参数 |
| --- | --- |
| `XL_Init`，`0x1800407F0` | Cdecl，UTF-8 配置目录，40 字节 packed 初始化结构：uint32 大小、uint32 flags=1、uint16 port=0、30 字节 peer ID=0 |
| `XL_CreateMagnetTask`，`0x1800460B0` | UTF-16 magnet、UTF-16 种子完整路径、uint32 输出任务 ID |
| `XL_CreateBTTask`，`0x180045FF0` | UTF-16 种子路径、UTF-16 保存目录、ANSI 文件选择字符串（空串下载全部）、uint32 输出任务 ID |
| `XL_CreateP2spTask`，`0x180045730` | 五个 UTF-16 字符串：URL、引用页、cookies、保存目录、文件名；uint32 输出任务 ID |
| `XL_QueryTaskInfo`，`0x180042A60` | uint32 任务 ID，916 字节 packed 输出；offset 0 大小、4 状态、8 错误、12 总大小、20 已下载、44 总资源数、48 使用中节点数 |
| `XL_QueryTaskFlow`，`0x180042B10` | uint32 任务 ID、int32 子文件索引（-1 汇总）、输出指针；36 字节 packed 头：size@0、uint64 分组数@4、分组数组指针@12。分组长 24 字节，子项长 16 字节：size@0、flags@4、uint64 接收字节@8。用 `XL_FreeTaskFlow` 配对释放 |
| `XL_SetP2SPTaskIdxURL`，`0x1800478A0` | uint32 任务 ID、UTF-16 原始 URL、uint32 字符数；代理任务保留原始资源索引 |
| `XL_AddHttpHeaderField`，`0x1800484A0` | uint32 任务 ID、UTF-8 字段名、UTF-8 值；设置 Worker Authorization 请求头 |
| `XL_StartTask` / `XL_StopTask` / `XL_DeleteTask` | uint32 任务 ID，返回 0 表示成功；删除任务不删除已下载文件 |
| `XL_UnInit` | 释放引擎；原生模块保留到工作进程退出 |

实测状态 3 为下载中、7 为完成；静态状态映射中 5 为停止、8 为失败。磁力任务完成时大小字段为 0，必须读取种子后再创建 BT 文件任务，不能将磁力解析成功视为文件下载完成。停止时先停止、再释放任务，最后反初始化；主界面通过独立工作进程承载 SDK、JSON Lines 传递进度，Windows event 传递取消信号。工作进程监视主进程退出，主进程对取消设置 10 秒退出上限。

P2P 统计来自接收流量子项的资源 flags。`sub_18016A4F0` 和 `sub_18016CA00` 确认迅雷 P2P 标志 `0x40000` 以及 BT/eMule 对应的 `0x200000/0x400000/0x800000` 来源，聚合掩码为 `0xE40000`；源站 `0x10000`、P2S 和 CDN 不计入该值。实测本机 HTTP 子项为 flags `0x10000`，BT 子项为 `0x210000`，源站与 P2P 字节均与传输相符。`XL_GetTaskProfileLog` 在完成时可能返回零流量，因此不使用它作为最终字节统计。

本机 SDK 另有 eMule 导出，但测试 ed2k 任务启动返回错误 3，未将其列为当前支持格式。

种子解析采用 [BencodeNET](https://github.com/Krusen/BencodeNET) 4.0.0，按标准 bencode 计算 info 字典 SHA-1，与 magnet BTIH 匹配后才下载；支持十六进制和 Base32 BTIH，拒绝路径穿越及超出本机 SDK 路径长度的种子。

参考了 [ying32/xldl](https://github.com/ying32/xldl) 和 [MyMiniThunder](https://github.com/cryzlasm/MyMiniThunder) 的生命周期封装思路，但它们的早期 HTTP 引擎结构不能用于本机 SDK。新版官方开放 SDK 的[接入流程](https://open.xunlei.com/doc/download/guide/access-flow)要求应用 token，且[快速接入文档](https://open.xunlei.com/doc/download/guide/quick-start)明确不开放 BT/magnet；本程序统一使用本机原生 SDK，已移除旧的开放 SDK 接入和登录窗体。

验证记录：本机 BEP 3 tracker + aria2 做种完成 512 KiB 文件下载、途中取消和续传，最终 SHA-256 与源文件一致；用户提供的 BTIH `3f00a7da8083edf2ea01a8b50e324642b32c2be4` 已完整下载，总大小 2,885,487,448 字节，全部 1,376 个 BT 分片的 SHA-1 均与种子匹配。

统一引擎后验证：本机 BT 流量中 P2P > 0、其他来源 = 0；HTTP 重定向、自定义文件名、停止续传、thunder 解码、HTTPS、FTP 及现有 Cloudflare Worker 均下载成功并通过内容校验。HTTP/FTP 源站测试 P2P = 0、其他来源 > 0。统一界面无引擎选择器，用户的磁力任务实测 P2P 接收 48 KiB。公开 HTTP 资源的 P2P 命中率不作保证。
