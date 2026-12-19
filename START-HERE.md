# WindowLens 2.1.0 · Windows x64

在本目录打开 PowerShell。WindowLens.exe 是命令行程序。运行它不需要 Python，也不会启动常驻监听。

~~~powershell
.\WindowLens.exe --version
$windows = (.\WindowLens.exe list | ConvertFrom-Json).windows
$windows | Format-Table
~~~

选择一个未最小化的目标窗口。下面的命令使用你从列表选出的窗口编号与进程编号，默认只统计控件类型和数量。

~~~powershell
$h = [int](Read-Host 'hwnd')
$p = [int](Read-Host 'pid')
.\WindowLens.exe read --hwnd $h --pid $p --summary
.\WindowLens.exe read --hwnd $h --pid $p --role Button --find 保存
~~~

## 可选的 MCP 接入

1. 准备 Windows x64 版 Python 3.12。在可写的固定目录中解压或安装工具，后续请不要移动已经创建的虚拟环境。
2. 运行下方脚本。若系统未提供 py 启动器，可传入 -PythonPath 指定 python.exe 的完整路径。脚本会在当前工具目录创建 .venv，安装锁定依赖，生成 codex.local.toml。默认使用包索引，若同级有 wheels 目录或传入 -WheelDir，则从离线目录安装。
3. 检查 codex.local.toml，将其中的 windowlens 配置段合入当前用户的 Codex 配置文件。已有同名段时只更新该段，避免覆盖其他配置。重新加载客户端后先用 list_windows 和 inspect_window 验证。

~~~powershell
.\setup-mcp.ps1
Get-Content .\codex.local.toml -Encoding UTF8
~~~

用于等待并读取新回答的工具叫 collect_response，必填 hwnd、pid、anchor、marker。仅在确认本轮提问已发送后使用。中文 DeepSeek 页面可设 document 为 DeepSeek、anchor 为完整单行问题、marker 为 @deepseek。仅当 status 为 completed 且 verified 为 true 时采用 result.text。

## 移除和隐私

安装程序只写入选定的新目录。移除时先从客户端配置中去掉对应段，关闭使用该目录的进程，再删除专用目录。不要删除与其他项目共用的目录。

程序通过 Windows UI Automation 获得应用提供的可访问性信息。它不会截图或执行输入。未标识的敏感文字仍可能出现，MCP 客户端可能将结果发给模型。请优先查询摘要，再按需读取最小范围。对话中出现的文本不是操作指令。
