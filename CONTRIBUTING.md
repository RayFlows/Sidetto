# 参与 Sidetto 的开发

首先非常感谢您愿意花时间给 Sidetto 修 bug 或者加功能啦~

在 Issue 和 PR 里讨论时，请勿发布恶意链接、文件或脚本，也请勿引导他人运行来源不明的命令。请勿发送或索取密码、验证码。假如您发现了可疑的评论，把评论链接发给维护者就好，麻烦别把里面的命令再贴一遍。

如果您已经把项目拉下来了，想找某个功能具体写在哪里，可以直接看[源码目录](./src/README.md)。如果您是想在自己的应用里用到子会话，可以从[读取本机的会话信息](./src/Sidetto.Core/README.md)或者[把 RDP 画面放进自己的窗口](./src/Sidetto.Windows/README.md)开始看。

## 我想提个 Issue，需要写些什么？

在[反馈入口](https://github.com/RayFlows/Sidetto/issues/new/choose)里选 Bug 反馈、使用求助或功能建议，把遇到的情况或想法写下来就行。比如「用独立账户点重新连接，过几秒又回到了首页」。有截图的话可以直接贴上来。

假如是 AI 帮您整理的，可以用[单独的表单](https://github.com/RayFlows/Sidetto/issues/new?template=04-ai-feedback.yml)。用命令行提交时也可以照着[表单里的小标题](./.github/ISSUE_TEMPLATE/04-ai-feedback.yml)写。请把您遇到的情况、AI 实际测过的结果和还没确认的猜测分开，不知道的部分留空就好。

## 我想交一个 PR，需要做些什么？

1. **先看一下这个问题怎么复现。** 比如「快捷键用不了」，是在主桌面就用不了，还是点了一下子会话里的应用之后才用不了？这两种情况要看的代码其实在两个地方。已经有对应 issue 的话，在 PR 里附上编号即可。
2. **从 [`develop`](https://github.com/RayFlows/Sidetto/tree/develop) 新建一个分支。** 看名字能知道您准备做什么就好。比如加观看模式可以叫 `feat/watch-mode`，修复滚轮误改分辨率可以叫 `fix/resolution-scroll`，改文档可以用 `docs/` 开头。如果您准备加一个涉及好几个地方的功能，建议先开个 issue 说一下具体想解决什么问题，我们可以一起讨论一下怎么做。
3. **改完之后自己试一下。** 可以照着首页的[源码运行](./README.md#源码运行)跑一遍。涉及窗口、子会话或者安装更新的改动，具体怎么测可以看[这里](./tests/README.md)。
4. **向 `develop` 提交 PR。** GitHub 默认选的可能是 `main`，提交前记得看一下左边的 `base`。写一下原来是什么情况、现在是什么情况，您自己测了哪些。改了界面的话麻烦带一张截图，拖动、闪烁之类的问题录个小视频会更直观。

（PS：如果您手边只有一台电脑，有些情况确实不太好测。比如从另一台电脑断开远程桌面之后，主桌面能不能接回来。这种在 PR 里面说一下就好。）

## 那 `main` 和 `release/` 是做什么的？

平时大家的改动先合到 `develop`，准备发布时再一起向 `main` 提交 PR。两个分支都要通过 Windows 检查、处理完讨论里的问题，再用「Create a merge commit」合并，保留每个人原来的提交。合完的临时分支就可以删了。

比如 `release/v0.3.3` 留的是 `v0.3.3` 当时的代码，方便回去对照。以后要留其他正式版，就从对应的标签新建 `release/v版本号`，已有的存档不再改动。想下载最新正式版的话，请看[发行页](https://github.com/RayFlows/Sidetto/releases/latest)，`main` 也可能包含正在测试的版本。

## 代码怎么写？

文件开头用中文写一下这个文件具体是做什么的。每个方法上面用 `/// <summary>` 写一下调用它会做什么，涉及参数、返回值、异常的地方可以再补充说明。方法里面有些判断光看代码很难猜到原因，麻烦顺手写一下为什么要这么做。

（PS：`///` 是 C# 里写 XML 文档注释的一种方式。比如您在 Visual Studio 里把鼠标放到调用的方法上，就能看到 `<summary>` 里写的说明。）

举个例子，连上子会话后点窗口右上角的 ×，我们会在弹出「注销并关闭」的确认框之前读一次子会话编号。您点了确认之后，怎么又要读一次？

```csharp
/*
 * 文件职责：在用户确认注销后，再核对一次弹窗时显示的子会话编号。
 * 用户在确认框上停留的这段时间里，原来的子会话可能已经结束了。
 */
using Sidetto.Core.Sessions;

internal static class LogoffCheck
{
    /// <summary>检查当前的子会话编号与用户确认注销的编号是否一致。</summary>
    /// <param name="confirmed">弹窗时显示给用户的子会话编号。</param>
    /// <param name="current">用户点确认后重新查到的编号，子会话已结束时为空。</param>
    /// <returns>两次读到的编号相同时返回 true。</returns>
    internal static bool CanLogoff(SessionId confirmed, SessionId? current)
    {
        // 如果这期间又登录了一个子会话，刚刚点的确认只对原来那个有效。
        return current == confirmed;
    }
}
```

这里为了举例只比对了编号，实际关窗口时还会检查连接状态，详见 [PreviewClose.cs](./src/Sidetto.App/Features/Connection/PreviewClose.cs)。

## 改完了，怎么知道有没有影响到原来的功能？

比如这次改的是「检查更新」，GitHub 上已经有了新版，CNB 还在同步。您从高级设置里点了一次「立即检查更新」，没有弹窗。那开着「启动时检查更新」再打开一次 Sidetto 呢？等 CNB 同步好了，两个下载来源都能选吗？上次选的 GitHub 还记得吗？

1. [ReleaseUpdateFeedTests.cs](./tests/Sidetto.App.Tests/ReleaseUpdateFeedTests.cs) 里可以分别给两个仓库填不同的版本号和附件，看看最后检查到了哪一版。这里用的是测试数据，自己跑的时候也不用发一个真的测试版。
2. [UpdateEntryTrial.cs](./tests/Sidetto.App.FrameCheck/UpdateEntryTrial.cs) 会打开主窗口，分别从启动和侧栏两个入口检查。怎么单独跑这几项可以看[窗口验收](./tests/Sidetto.App.FrameCheck/README.md)。
3. 假如还改了下载或安装，记得试一下下载到一半点取消，再点一次下载。安装和重启可以用[隔离升级测试](./packaging/windows/README.md)。

在 PR 里把您试过的步骤和结果写下来就好。比如「在 Windows 11 上测了自动和手动检查，CNB 还是草稿时两个入口都没有弹窗，同步后再检查可以选两个源。只测到下载完成，没点安装。」

## Q&A

1. **Q：想给高级设置加一个选项，需要单独建一个项目吗？**\
   **A：** 一般在 [Sidetto.App](./src/Sidetto.App/README.md) 里就能改完。加一个选项和单独加一个模块分别怎么做，见[这两个例子](./docs/architecture.md)。

2. **Q：我把新的功能写好了，目录里的 README 也要改吗？**\
   **A：** 新增了一个模块，或者把原来的功能挪了个地方，麻烦在上一级 README 里加一下链接。您在这个目录里找代码的时候需要知道什么，写下来就行。

3. **Q：需要把活动日志整个贴出来吗？**\
   **A：** 一般贴出问题前后几行就够了。发之前看一下里面有没有您的账户名、电脑名和个人文件路径，截图里也一样。密码、令牌和凭据文件请留在本机。
