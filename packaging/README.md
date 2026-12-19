# 构建 Windows 发行包

在 Windows x64 仓库根目录执行以下命令。脚本使用 .NET Framework 自带的 C# 编译器，先编译命令行程序，再生成安装程序与便携包。

~~~powershell
.\packaging\build-release.ps1
Get-FileHash .\dist\*.exe, .\dist\*.zip -Algorithm SHA256
Get-Content .\dist\SHA256SUMS.txt
~~~

默认输出到 dist 目录。已有同名产物时构建会停止，使用 -OutDir 选一个新目录即可。校验清单用于核对同一次构建的文件，重编译或重新压缩可能产生新的摘要。

| 文件 | 用途 |
| --- | --- |
| WindowLens-2.1.0-Setup-x64.exe | 选择安装位置，写入新的版本目录 |
| WindowLens-2.1.0-win-x64.zip | 直接解压使用，文件内容与安装版一致 |
| SHA256SUMS.txt | 上述两份文件的 SHA-256 摘要 |

安装程序只写入新目录，遇到已存在的目标会停止。它不注册服务、不改 PATH、不下载依赖、不修改客户端设置。需要 MCP 时按照 [安装说明](../START-HERE.md) 单独准备 Python 环境。自动化验证可以通过 --target 参数指定不存在的完整目标路径。返回码 0 表示成功或交互式取消，1 表示安装失败，2 表示参数错误。

构建脚本不包含代码签名步骤。发行前请核对实际构建物和校验清单，把生成文件放在独立的发行附件里。不要发布虚拟环境、个人配置或真实窗口采集记录。
