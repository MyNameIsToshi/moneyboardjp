using MoneyBoardApi;
using MoneyBoardShared;
using Xunit;

namespace MoneyBoardApi.Tests;

// DataApi.IsStructurallyValid（保存前のデータ健全性ガード）の純粋ロジックを検証する。
public class DataApiValidationTests
{
    [Fact]
    public void Valid_SmallEnvelope_ReturnsTrue()
    {
        var env = new DataEnvelope
        {
            Settings = new SettingsPart { Accounts = { new Account() } },
        };
        env.Months["202606"] = new MonthPart();

        Assert.True(DataApi.IsStructurallyValid(env, out var reason));
        Assert.Equal("", reason);
    }

    [Fact]
    public void NullSettings_IsAllowed()
    {
        // POST は設定変更なしのとき Settings=null（月次のみ送る）。これを拒否しない。
        var env = new DataEnvelope { Settings = null };
        env.Months["202606"] = new MonthPart();

        Assert.True(DataApi.IsStructurallyValid(env, out _));
    }

    [Fact]
    public void TooManyAccounts_ReturnsFalse_WithReason()
    {
        var env = new DataEnvelope { Settings = new SettingsPart() };
        for (int i = 0; i < 101; i++) env.Settings.Accounts.Add(new Account());   // 上限100

        Assert.False(DataApi.IsStructurallyValid(env, out var reason));
        Assert.Contains("accounts", reason);
    }

    [Fact]
    public void TooManyFixedIncomes_ReturnsFalse_WithReason()
    {
        var env = new DataEnvelope { Settings = new SettingsPart() };
        for (int i = 0; i < 501; i++) env.Settings.FixedIncomes.Add(new FixedIncome());   // 上限500

        Assert.False(DataApi.IsStructurallyValid(env, out var reason));
        Assert.Contains("fixedIncomes", reason);
    }

    [Fact]
    public void MaxMonthsPerSave_FitsTransactionalBatchWithSettings()
    {
        // settings 1 件＋月次が Cosmos の TransactionalBatch 上限（100 操作）に収まること（#160）。
        Assert.True(DataApi.MaxMonthsPerSave + 1 <= 100);
    }

    [Fact]
    public void MonthsAtLimit_WithSettings_ReturnsTrue()
    {
        var env = new DataEnvelope { Settings = new SettingsPart() };
        for (int i = 0; i < DataApi.MaxMonthsPerSave; i++) env.Months[$"m{i}"] = new MonthPart();

        Assert.True(DataApi.IsStructurallyValid(env, out _));
    }

    [Fact]
    public void TooManyMonths_ReturnsFalse()
    {
        var env = new DataEnvelope { Settings = new SettingsPart() };
        for (int i = 0; i <= DataApi.MaxMonthsPerSave; i++) env.Months[$"m{i}"] = new MonthPart();   // 上限+1

        Assert.False(DataApi.IsStructurallyValid(env, out var reason));
        Assert.Contains("months", reason);
    }

    [Fact]
    public void TooManyCardDetailsInMonth_ReturnsFalse()
    {
        var env = new DataEnvelope { Settings = new SettingsPart() };
        var mo = new MonthPart();
        for (int i = 0; i < 5001; i++) mo.CardDetails.Add(new CardDetail());   // 上限5000
        env.Months["202606"] = mo;

        Assert.False(DataApi.IsStructurallyValid(env, out var reason));
        Assert.Contains("cardDetails", reason);
    }

    [Fact]
    public void TooManyDebitsInLedger_ReturnsFalse()
    {
        var env = new DataEnvelope { Settings = new SettingsPart() };
        var mo = new MonthPart();
        var ledger = new Ledger();
        for (int i = 0; i < 1001; i++) ledger.Debits.Add(new Debit());   // 上限1000
        mo.Ledgers["a"] = ledger;
        env.Months["202606"] = mo;

        Assert.False(DataApi.IsStructurallyValid(env, out var reason));
        Assert.Contains("debits", reason);
    }

    [Fact]
    public void UndefinedAccountType_ReturnsFalse_WithReason()
    {
        // 細工したリクエスト等による未定義の AccountType 値（#164・#147からの申し送り）。
        var env = new DataEnvelope
        {
            Settings = new SettingsPart { Accounts = { new Account { Type = (AccountType)999 } } },
        };

        Assert.False(DataApi.IsStructurallyValid(env, out var reason));
        Assert.Contains("accountType", reason);
    }

    [Fact]
    public void DefinedAccountTypes_AreAllAccepted()
    {
        var env = new DataEnvelope
        {
            Settings = new SettingsPart
            {
                Accounts =
                {
                    new Account { Type = AccountType.Normal },
                    new Account { Type = AccountType.Wallet },
                    new Account { Type = AccountType.EMoney },
                },
            },
        };

        Assert.True(DataApi.IsStructurallyValid(env, out var reason));
        Assert.Equal("", reason);
    }
}
