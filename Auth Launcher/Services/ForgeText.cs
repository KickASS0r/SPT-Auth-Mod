namespace SptAuth.Services;

/// <summary>Texts of the comparison with the Forge, the same in the host and the launcher. A missing language does not compile.</summary>
public static class ForgeText
{
    private sealed record Row(string En, string De, string Ru, string Zh);

    /// <summary>Language of the window: "en", "de", "ru" or "zh".</summary>
    public static Func<string> Language { get; set; } = () => "en";

    public static string T(string key)
    {
        var row = Table[key];
        return Language() switch { "de" => row.De, "ru" => row.Ru, "zh" => row.Zh, _ => row.En };
    }

    public static string F(string key, params object?[] args) => string.Format(T(key), args);

    private static readonly Dictionary<string, Row> Table = new()
    {
        ["Check"] = new("Check for updates", "Auf Updates prüfen", "Проверить обновления", "检查更新"),
        ["Hint"] = new("Asks the Forge (sp-mod.com) for newer versions, from then on whenever this program opens and once a day. It then sees ids and versions of your mods, the SPT version and your IP address. Nothing is installed.", "Fragt die Forge (sp-mod.com) nach neueren Versionen, ab dann bei jedem Öffnen und einmal am Tag. Sie sieht dabei Kennungen und Versionen deiner Mods, die SPT-Version und deine IP-Adresse. Installiert wird nichts.", "Запрашивает у Forge (sp-mod.com) новые версии, затем при каждом запуске программы и раз в день. Сайт увидит идентификаторы и версии модов, версию SPT и ваш IP-адрес. Ничего не устанавливается.", "向 Forge（sp-mod.com）查询新版本，之后每次打开程序时以及每天查询一次。该网站会看到模组的标识和版本、SPT 版本以及你的 IP 地址。不会安装任何内容。"),
        ["Checking"] = new("Asking the Forge…", "Frage die Forge…", "Запрашиваю Forge…", "正在查询 Forge…"),
        ["Summary"] = new("SPT {0}: {1} updates, {2} blocked, {3} current, {4} not for this SPT, {5} not checkable", "SPT {0}: {1} Updates, {2} blockiert, {3} aktuell, {4} nicht für dieses SPT, {5} nicht prüfbar", "SPT {0}: обновлений {1}, заблокировано {2}, актуальных {3}, не для этой SPT {4}, не проверить {5}", "SPT {0}：{1} 个可更新，{2} 个受阻，{3} 个已是最新，{4} 个不适用于此 SPT，{5} 个无法检查"),
        ["Update"] = new("Update {0}", "Update {0}", "Обновление {0}", "可更新 {0}"),
        ["UpdateTip"] = new("A newer version for your SPT is on the Forge. Read its notes first: players may need the same version.", "Auf der Forge gibt es eine neuere Version für dein SPT. Lies zuerst ihre Hinweise: Mitspieler brauchen eventuell dieselbe Version.", "На Forge есть более новая версия для вашей SPT. Сначала прочитайте описание: другим игрокам может понадобиться та же версия.", "Forge 上有适用于你的 SPT 的新版本。请先阅读说明：其他玩家可能需要相同版本。"),
        ["Blocked"] = new("{0} blocked", "{0} blockiert", "{0} заблокировано", "{0} 受阻"),
        ["BlockedTip"] = new("There is a newer version, but these mods do not work with it yet: {0}", "Es gibt eine neuere Version, aber diese Mods kommen damit noch nicht zurecht: {0}", "Есть более новая версия, но с ней пока не работают эти моды: {0}", "有新版本，但以下模组尚不兼容：{0}"),
        ["BlockedNeeds"] = new("There is a newer version, but it needs another mod in a version that does not fit your mods or your SPT. Details are on its page.", "Es gibt eine neuere Version, aber sie braucht einen anderen Mod in einer Version, die nicht zu deinen Mods oder deinem SPT passt. Näheres steht auf ihrer Seite.", "Есть более новая версия, но ей нужен другой мод в версии, которая не подходит к вашим модам или вашей SPT. Подробности на её странице.", "有新版本，但它需要另一个模组的某个版本，而该版本与你的模组或 SPT 不匹配。详情见其页面。"),
        ["NoVersion"] = new("Not for this SPT", "Nicht für dieses SPT", "Не для этой SPT", "不适用于此 SPT"),
        ["NoVersionTip"] = new("The Forge lists no version for your SPT. The mod may still work.", "Die Forge führt keine Version für dein SPT. Der Mod kann trotzdem funktionieren.", "На Forge нет версии для вашей SPT. Мод всё же может работать.", "Forge 上没有适用于你的 SPT 的版本。该模组仍可能正常工作。"),
        ["OtherVersionTip"] = new("The Forge does not list the installed version for your SPT. The newest one there for your SPT is {0}. The mod may still work.", "Die Forge führt die installierte Version nicht für dein SPT. Die neueste dort für dein SPT ist {0}. Der Mod kann trotzdem funktionieren.", "На Forge установленная версия не указана для вашей SPT. Последняя там для вашей SPT: {0}. Мод всё же может работать.", "Forge 未将已安装的版本列为适用于你的 SPT。那里适用于你的 SPT 的最新版本是 {0}。该模组仍可能正常工作。"),
        ["Current"] = new("Current", "Aktuell", "Актуален", "已是最新"),
        ["CurrentTip"] = new("The Forge has no newer version for your SPT.", "Die Forge hat keine neuere Version für dein SPT.", "На Forge нет более новой версии для вашей SPT.", "Forge 上没有适用于你的 SPT 的更新版本。"),
        ["Unlisted"] = new("Not checkable", "Nicht prüfbar", "Не проверить", "无法检查"),
        ["UnlistedTip"] = new("The installed version is not on the Forge and newer than the last one for your SPT there ({0}).", "Die installierte Version steht nicht auf der Forge und ist neuer als die letzte dort für dein SPT ({0}).", "Установленной версии нет на Forge, она новее последней там для вашей SPT ({0}).", "已安装的版本不在 Forge 上，且比那里适用于你的 SPT 的最新版本（{0}）更新。"),
        ["Absent"] = new("Not on the Forge", "Nicht auf der Forge", "Нет на Forge", "不在 Forge 上"),
        ["AbsentTip"] = new("The Forge does not know the id of this mod.", "Die Forge kennt die Kennung dieses Mods nicht.", "Forge не знает идентификатор этого мода.", "Forge 不认识此模组的标识。"),
        ["NoVersionNumber"] = new("Not checkable", "Nicht prüfbar", "Не проверить", "无法检查"),
        ["NoVersionNumberTip"] = new("The mod names no usable version number.", "Der Mod nennt keine verwertbare Versionsnummer.", "Мод не указывает пригодный номер версии.", "该模组没有可用的版本号。"),
        ["FileVersionTip"] = new("The version of this mod cannot be read, {0} is only the one of its file and often out of date. The newest one for your SPT on the Forge is {1}. Compare it yourself.", "Die Version dieses Mods ist nicht lesbar, {0} ist nur die seiner Datei und oft veraltet. Die neueste auf der Forge für dein SPT ist {1}. Vergleiche selbst.", "Версию этого мода не удалось прочитать, {0} — лишь версия его файла, часто устаревшая. Последняя на Forge для вашей SPT: {1}. Сравните сами.", "无法读取此模组的版本，{0} 只是其文件的版本，往往已过时。Forge 上适用于你的 SPT 的最新版本是 {1}。请自行比较。"),
        ["Unanswered"] = new("Not checkable", "Nicht prüfbar", "Не проверить", "无法检查"),
        ["UnansweredTip"] = new("The Forge gave no usable answer for this mod. Try again later.", "Die Forge hat zu diesem Mod keine brauchbare Antwort gegeben. Versuch es später erneut.", "Forge не дал пригодного ответа об этом моде. Повторите позже.", "Forge 未对此模组给出可用的响应。请稍后重试。"),
        ["NoId"] = new("Not checkable", "Nicht prüfbar", "Не проверить", "无法检查"),
        ["NoIdTip"] = new("The mod names no id the Forge could be asked for.", "Der Mod nennt keine Kennung, nach der sich die Forge fragen ließe.", "Мод не указывает идентификатор, по которому можно запросить Forge.", "该模组没有可用于查询 Forge 的标识。"),
        ["OtherPart"] = new("Judged by the other part of this mod with version {0}.", "Beurteilt nach dem anderen Teil dieses Mods mit Version {0}.", "Оценено по другой части этого мода с версией {0}.", "根据此模组另一部分的版本 {0} 判断。"),
        ["NameThere"] = new("Name on the Forge: {0}", "Name auf der Forge: {0}", "Название на Forge: {0}", "在 Forge 上的名称：{0}"),
        ["Open"] = new("Click: open the page on the Forge", "Klick: Seite auf der Forge öffnen", "Щелчок: открыть страницу на Forge", "点击：打开 Forge 页面"),
        ["ErrNetwork"] = new("The Forge cannot be reached: {0}", "Die Forge ist nicht erreichbar: {0}", "Forge недоступен: {0}", "无法连接 Forge：{0}"),
        ["ErrBusy"] = new("The Forge takes no more requests for now. Try again in a minute.", "Die Forge nimmt gerade keine Anfragen mehr an. Versuch es in einer Minute erneut.", "Forge пока не принимает запросы. Повторите через минуту.", "Forge 暂时不接受更多请求。请一分钟后重试。"),
        ["ErrUnknownSpt"] = new("The Forge does not know SPT {0}.", "Die Forge kennt SPT {0} nicht.", "Forge не знает SPT {0}.", "Forge 不认识 SPT {0}。"),
        ["ErrNoServer"] = new("The version of SPT cannot be read: no SPTarkov.Server.Core.dll in {0}. Check the folder in the settings.", "Die SPT-Version ist nicht lesbar: keine SPTarkov.Server.Core.dll in {0}. Prüfe den Ordner in den Einstellungen.", "Не удалось прочитать версию SPT: нет SPTarkov.Server.Core.dll в {0}. Проверьте папку в настройках.", "无法读取 SPT 版本：{0} 中没有 SPTarkov.Server.Core.dll。请检查设置中的文件夹。"),
        ["ErrAnswer"] = new("The Forge gave an unexpected answer ({0}).", "Die Forge hat unerwartet geantwortet ({0}).", "Forge дал неожиданный ответ ({0}).", "Forge 返回了意外的响应（{0}）。"),
        ["Daily"] = new("Check once a day", "Einmal am Tag prüfen", "Проверять раз в день", "每天检查一次"),
        ["Badge"] = new("Mod updates on the Forge: {0}", "Mod-Updates auf der Forge: {0}", "Обновления модов на Forge: {0}", "Forge 上的模组更新：{0}"),
    };
}
