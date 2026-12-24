namespace MoneyBoardShared;

/// <summary>
/// アプリのバージョン表示・更新検知（#86）に関する純粋ロジック。
/// 「起動時にlocalStorageへ保存した前回バージョンと現在のAppVersionを比較する」方式（事後報告）を採用した。
/// </summary>
public static class AppVersionMath
{
    /// <summary>
    /// csproj の &lt;Version&gt;（AssemblyInformationalVersionAttribute）から "vX.Y.Z" 表示用文字列を作る。
    /// SourceLink 併用時に付与されるビルドメタ（'+'以降）は落とす。未設定なら空文字。
    /// </summary>
    public static string FormatDisplayVersion(string? informationalVersion) =>
        string.IsNullOrEmpty(informationalVersion) ? "" : "v" + informationalVersion.Split('+')[0];

    /// <summary>
    /// 前回記録したバージョン（lastSeenVersion）と現在のバージョンが異なるか＝更新通知を出すべきか。
    /// 初回起動（lastSeenVersion が空＝未記録）は「更新された」わけではないため通知しない。
    /// </summary>
    public static bool ShouldNotifyUpdate(string? lastSeenVersion, string currentVersion) =>
        !string.IsNullOrEmpty(lastSeenVersion) && lastSeenVersion != currentVersion;
}
