# WindowLens 2.1 接口参考

命令行输出 UTF-8 JSON。选取目标时使用 list_windows，随后传入对应的 hwnd 和 pid。列表省略标题。终端、浏览器或编辑器可能有多个同名窗口，重开窗口后请刷新列表。最小化、隐藏、已关闭或所属进程不匹配的目标会被拒绝。

| MCP 工具 | 命令行子命令 | 用途 |
| --- | --- | --- |
| list_windows | list | 获取窗口句柄、进程、应用名和前台状态 |
| inspect_window | read | 按类型、名称或自动化编号过滤，按需返回边界 |
| window_changes | diff | 对同一窗口进行两次采样，列出新增、移除与变化 |
| read_document | document | 按范围获取可访问文档和游标 |
| read_incremental | incremental | 读取下一段或末尾追加内容 |
| watch_window | watch | 等待一次变化通知或超时，返回统计 |
| wait_for_element | wait | 等待指定类型或文字的可见控件出现，返回首个匹配 |
| wait_for_completion | complete | 根据本轮问题、完成信号和稳定期返回状态 |
| collect_response | collect | 在一次调用中等待、合并增量和校验最终回答 |

## 控件树

- MCP 的 inspect_window 默认 summary=true，传 false 才返回节点。CLI 使用 --summary 获取摘要。通过 role 精确匹配控件类型，find 对控件名和 AutomationId 做不区分大小写的子串搜索。boxes 提供屏幕边界，顺序为左、上、宽、高。
- coverage=partial 时检查 limitHit、depthCuts 和 failures。limit 默认为 600，MCP 最大 1500，CLI 最大 5000。depth 默认为 24，最大 64。限制作用于筛选之前的遍历。containers_only 表示只看到了容器。controls 也不能保证所有页面文字都可用。
- diff 默认相隔 1000 毫秒，短暂出现又消失的控件可能被遗漏。筛选条件变化、列表重排或控件重建也可能表现为新增或移除。
- 密码控件依赖应用的 IsPassword 标记。程序省略已标记密码控件的名称、自动化编号及子树。检测到文档包含标记的密码框时，拒绝读取该文档正文。

## 文档与游标

用 document 匹配标题片段，目标应有唯一可见的 UIA Document，并支持 TextPattern。普通文本模式的 anchor 匹配最后一个去掉首尾空白后相等的整行，marker 取它后面第一个指定字符串。文档读取可省略这两个参数，完成等待则必须同时提供。

每次返回最多 8000 个 UTF-16 单元，原始采集范围另有 100 万单元的上限。续读时传回 cursor，保持 hwnd、pid、document、anchor 和 marker 一致。游标包含文档身份摘要、已读长度和前缀摘要。遇到 reset_required 时核实目标，再重新读取必要片段。增量读取只返回新增文字，但本地仍需核对已读前缀。

## 监听与资源

新回答优先使用 collect_response。回调只唤醒工作线程，密集通知在约 450 毫秒内合并，约 2.5 秒做一次兜底复查。完成校验要求正文非空、出现结束信号、正文在稳定期内一致。verified 对比的是拼接结果与最终观测文本。发生前缀改写时保留相同部分，替换变化的后缀。updates 表示文本更新次数，rewrites 表示已读前缀发生变化的次数。

~~~powershell
# 先按仓库首页示例确定 $h、$p。此前应已在目标页面提交对应问题。
$pair = @('--hwnd', $h, '--pid', $p)
$section = @('--document','DeepSeek','--anchor','请用一句话说明什么是无障碍接口。','--marker','@deepseek')
$done = .\WindowLens.exe collect @pair @section --timeout 60000 --stable 1200 --max-chars 8000 | ConvertFrom-Json
if ($done.status -eq 'completed' -and $done.verified) {
    $part = $done.result
    $part.text
    while ($part.more) {
        $part = .\WindowLens.exe incremental @pair @section --cursor $part.cursor | ConvertFrom-Json
        if ($part.status -ne 'ok') { throw '文档内容已变化，请核对目标后重读' }
        $part.text
    }
}
~~~

中文 DeepSeek 模式检查站点和最新问答的位置，通过回答下的“朗读”或“本轮消耗额度”等控件判断是否出现结束信号。仅支持匹配最新一轮的单行提问。页面改版、切换标签、虚拟列表和语言变化都可能使其无法识别。等待超时、没有变化或找不到提问均不能视为已完成。

MCP 的 timeout_ms、stable_ms、max_chars 分别对应 CLI 的 --timeout、--stable、--max-chars。超时范围 200 至 120000 毫秒。稳定期范围 300 至 10000 毫秒且必须短于超时。发生阻塞时，进程级保护可能另外等待约 12 秒。MCP 宿主最多同时执行四个工作进程。宿主待命时不注册桌面监听。任务正常结束或超时会注销事件，取消时进程退出并由系统回收资源。
