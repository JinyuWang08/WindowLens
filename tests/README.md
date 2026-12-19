# 本机隔离测试

在 Windows x64 已登录且未锁定的交互式桌面上运行。先按仓库说明在根目录生成 WindowLens.exe。前两项只使用 Windows PowerShell 5.1 与系统 .NET Framework。第三项还需要已安装仓库 Python 依赖的解释器。

在仓库根目录依次执行下列命令。若虚拟环境名称不同，请替换最后一行中的解释器路径。

~~~powershell
powershell.exe -NoProfile -STA -File .\tests\test.ps1
powershell.exe -NoProfile -STA -File .\tests\test_stream.ps1
& .\.venv\Scripts\python.exe -I -B .\tests\test_mcp.py
~~~

每项成功时显示 PASS，失败时返回非零退出码。请逐项执行，以免多个 UIA 客户端争用系统资源，影响有时间限制的断言。

| 文件 | 覆盖范围 |
| --- | --- |
| test.ps1 | 临时 WinForms 窗口、控件名称与边界、密码标记遮蔽、事件与轮询回退、超时、增删和状态变化 |
| test_stream.ps1 | 临时 WPF 文档、分段生成、停顿、结束标志、前缀改写、增量续读、单进程收集 |
| test_mcp.py | 通过标准输入输出启动本地 MCP 服务，检查 9 个工具声明，实际调用 8 个范围限定的工具。另测取消、超时、错误 PID 和宿主退出后的子进程回收 |
| fixture.ps1 | 由 test_mcp.py 自动启动的临时 WPF 夹具，无需手动运行 |

测试只使用脚本新建的近透明窗口以及脚本内部的示例文字，不会点击、键入、请求网络或操作浏览器。所有读取都指定测试窗口的句柄和进程编号。为避免枚举其他应用，list_windows 仅检查注册信息。执行期间不需要提供个人页面、账户或凭证。临时窗口和测试进程在结束后关闭。
