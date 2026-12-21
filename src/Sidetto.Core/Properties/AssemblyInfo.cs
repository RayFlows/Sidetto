/*
 * 文件名称：AssemblyInfo.cs
 * 文件职责：
 *   声明子会话内部启动协议仅对受控 Windows 启动程序集和会话代理程序集可见。
 *
 * 设计边界：
 *   - 协议 DTO 不作为业务调用方可随意构造的公开 API。
 *   - 只授予仓库内指定程序集访问权限。桌面程序和界面验收对共享文字的访问见项目文件。
 */

using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("Sidetto.Windows")]
[assembly: InternalsVisibleTo("Sidetto.SessionAgent")]
[assembly: InternalsVisibleTo("Sidetto.Core.Tests")]
