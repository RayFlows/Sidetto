// 文件职责：传递后台一次读取的系统状态与同一轮的身份核验结果，供协调器和首页共同使用。
using Sidetto.Core.Sessions;

namespace Sidetto.App;

internal sealed record SessionObservation(bool Enabled, SessionSnapshot Parent, SessionSnapshot? Child, SessionAccounts Accounts);
