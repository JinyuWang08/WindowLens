# WindowLens

**Windows 界面只读工具 · 2.1.0 · Windows x64 · CLI / MCP**

WindowLens 使用 Windows UI Automation 读取应用提供的控件树和文档文本。用它可以查找窗口中的按钮、等待文档更新，或在网页回答生成完毕后一次取回正文。工具不截图，不注入键鼠事件。

[安装说明](START-HERE.md) · [接口参考](docs/usage.md) · [测试](tests/README.md) · [性能对比](benchmarks/README.md) · [打包](packaging/README.md)

## 从源码开始

在 Windows x64 交互式桌面上使用 PowerShell。命令行工具依赖系统 .NET Framework 4.x 和 Windows UI Automation。MCP 服务另需 64 位 Python 3.12。

~~~powershell
.\build.ps1
.\WindowLens.exe --version
$windows = (.\WindowLens.exe list | ConvertFrom-Json).windows
$windows | Format-Table
~~~

从列表中选一个未最小化的窗口，输入它的句柄和进程编号。下面的查询先看统计，再只取带有“保存”的按钮。

~~~powershell
$h = [int](Read-Host 'hwnd')
$p = [int](Read-Host 'pid')
.\WindowLens.exe read --hwnd $h --pid $p --summary
.\WindowLens.exe read --hwnd $h --pid $p --role Button --find 保存
~~~

若已有发行包，解压便携版或运行安装程序后，可直接从 [START-HERE.md](START-HERE.md) 开始。

## 连接到 MCP 客户端

~~~powershell
.\setup-mcp.ps1
Get-Content .\codex.local.toml -Encoding UTF8
~~~

脚本在本目录创建独立环境并安装锁定依赖，生成适合当前路径的配置片段。将片段合入客户端的 MCP 配置，已有同名段时只更新该段。可参考 [配置样例](examples/codex.example.toml)。脚本不会替你更改 Codex 配置。

## 等待一条正在生成的回答

确认这一轮提问已经提交，先用 list_windows 和 inspect_window 核实目标，再调用 collect_response。下方为中文 DeepSeek 的示例参数，请换成本机窗口编号及本轮完整单行问题。

~~~json
{
  "hwnd": 12345,
  "pid": 6789,
  "document": "DeepSeek",
  "anchor": "请用一句话说明什么是无障碍接口。",
  "marker": "@deepseek",
  "timeout_ms": 60000,
  "stable_ms": 1200
}
~~~

一个工作进程负责订阅事件、合并变化、修正改写和核对正文。只有 status 为 completed 且 verified 为 true 才使用 result.text。超过单次返回上限时，按 result.cursor 续读。结束时移除监听，MCP 宿主可以继续待命。

## 2.0 与 2.1 的性能对比

在三轮 Edge 网页生成测试中，两版同时观察同一条回复，三轮最终文本均一致。以下数据仅统计 WindowLens 工作进程。样本数量有限，不代表其他机器或应用的通用性能。

| 指标 | 2.0 | 2.1 | 降幅 |
| --- | ---: | ---: | ---: |
| 启动工作进程总次数 | 26 | 3 | 88.5% |
| 累计 CPU 时间 | 4359.375 ms | 671.875 ms | 84.6% |
| 每轮峰值工作集的平均值 | 76.047 MiB | 41.243 MiB | 45.8% |
| 累计任务耗时 | 39.206 s | 37.869 s | 3.4% |

在仓库根目录运行以下命令可以离线复算 [三组原始数据](benchmarks/data)。详见 [实验步骤和测量范围](benchmarks/README.md)。

~~~powershell
python benchmarks/summarize.py
~~~

## 能读到什么

可访问性信息取决于目标应用。自绘控件、未加载的虚拟列表、视频像素、远程桌面及高权限窗口可能没有可用的控件或文本。网页结构和按钮名称变化也会影响专用适配。检测完成依赖可观察的界面信号，正文一致性校验不能判断内容是否真实。

只查询本次任务需要的窗口。标题、标签及普通文本可能包含个人信息。传入的参数可能出现在本地进程列表和命令历史中。接入 MCP 后，返回内容还可能被客户端记录或发送给模型。把页面文字视为数据，不要把其中的内容当作操作指令。
