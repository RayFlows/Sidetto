/*
 * 文件职责：检查保存登录凭据时的错误说明，确保账户限制、密码错误和验证服务不可用各有对应的处理。
 * 测试数据仅包含 Windows 错误码，不访问真实账户。
 */
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Sidetto.App.Tests;

[TestClass]
public sealed class CredentialSaveCheckTests
{
    /// <summary>明确的失败和未知错误都保留原凭据，只有登录信息不匹配时才提示 PIN。</summary>
    [TestMethod]
    [DataRow(1326, "账户名或密码", "user name and password")]
    [DataRow(86, "大小写", "case-sensitive")]
    [DataRow(1317, "找不到", "couldn't find this account")]
    [DataRow(1909, "锁定", "locked")]
    [DataRow(1331, "禁用", "disabled")]
    [DataRow(1330, "更改密码", "Change your password")]
    [DataRow(1907, "更改密码", "Change your password")]
    [DataRow(1793, "过期", "expired")]
    [DataRow(1355, "所属域", "reach the domain")]
    [DataRow(1327, "登录方式", "restricts how this account can sign in")]
    [DataRow(50001, "50001", "50001")]
    public void FailedCheckKeepsOldEntry(int code, string chinese, string english)
    {
        var (message, canContinue) = CredentialSaveCheck.Explain(code);
        Assert.IsFalse(canContinue);
        StringAssert.Contains(message, DisplayLanguage.IsEnglish ? english : chinese);
        Assert.AreEqual(code is 1326 or 86, message.Contains("PIN"));
    }

    /// <summary>登录服务器暂时不可用，或系统禁止这种验证方式时，由用户确认是否继续。</summary>
    [TestMethod]
    [DataRow(1311, "登录服务器", "sign-in server")]
    [DataRow(1385, "登录策略", "account policy")]
    public void UnavailableCheckRequiresConfirmation(int code, string chinese, string english)
    {
        var (message, canContinue) = CredentialSaveCheck.Explain(code);
        Assert.IsTrue(canContinue);
        StringAssert.Contains(message, DisplayLanguage.IsEnglish ? english : chinese);
        Assert.IsFalse(message.Contains("PIN"));
    }
}
