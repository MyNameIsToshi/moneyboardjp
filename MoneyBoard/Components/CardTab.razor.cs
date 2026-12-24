namespace MoneyBoard.Components;

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.JSInterop;
using MoneyBoard.Services;
using MoneyBoardShared;
using static MoneyBoard.MoneyFormat;

// CardTab.razor の code-behind。markup・ディレクティブ(@inject)は .razor 側に残し、
// 明細編集・折りたたみ/ソート・CSV取込・一括カテゴリの UI ロジックをこの partial class に集約する。
// CSV パース(CardCsvParser)・重複除外(LedgerEngine) は Shared でテスト済みの純粋ロジックを利用する。
public partial class CardTab
{
    [CascadingParameter(Name = "IsMobile")] public bool IsMobile { get; set; }
    [CascadingParameter(Name = "IsMasked")] public bool IsMasked { get; set; }

    private MonthData Mo = new();

    // スマホ：明細編集シートで開いている明細（直接編集・即時保存）
    private string? _editDetailId;
    private bool _isNewDetail;   // ＋追加で開いた新規明細か（未入力で閉じたら破棄）
    private CardDetail? EditingDetail => _editDetailId is null ? null : Mo.CardDetails.FirstOrDefault(d => d.Id == _editDetailId);
    private void OpenDetail(string id) { _editDetailId = id; _isNewDetail = false; }
    private string CatName(string? catId) => Svc.CategoryById(catId)?.Name ?? "未分類";

    private void CloseDetail()
    {
        // 利用先が空・金額0のまま閉じた新規明細は追加しない（破棄）。
        if (_isNewDetail && EditingDetail is { } d && string.IsNullOrWhiteSpace(d.Name) && d.Amount == 0)
        {
            var id = _editDetailId;
            _editDetailId = null;
            _isNewDetail = false;
            if (id != null) RemoveDetail(id);
            return;
        }
        _editDetailId = null;
        _isNewDetail = false;
    }

    // シートから削除：シートを閉じてから削除（明細は確認なしで即削除＝従来挙動）
    private void DeleteEditingDetail()
    {
        var id = _editDetailId;
        _editDetailId = null;
        if (id != null) RemoveDetail(id);
    }

    protected override void OnInitialized() => Mo = Svc.EnsureMonth(Svc.CardMonth);

    // いずれかのダイアログ表示中は背面スクロールをロック（CSV種別選択/AI読取/一括カテゴリ/破棄確認/明細編集シート）。
    private bool AnyDialogOpen => _importCardId != null || _shotCardId != null || ShowBulk || _bulkConfirmCancel || EditingDetail is not null;
    private bool _scrollLocked;

    // 月次タブから遷移したとき：対象カードだけ展開し他は畳んで、その位置までスクロールする。
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (AnyDialogOpen != _scrollLocked)
        {
            _scrollLocked = AnyDialogOpen;
            await JS.InvokeVoidAsync("moneyboardViewport.setBodyScrollLock", _scrollLocked);
            // AI読取busy中も _shotCardId が非nullのままのため、この一箇所で自動的にカバーされる（#141）。
            Overlay.SetOpen(nameof(CardTab), AnyDialogOpen);
        }

        var target = Svc.ScrollToCardId;
        if (target == null) return;
        Svc.ScrollToCardId = null;            // 一度きりで消費

        // 既定は折りたたみ。_toggled は「展開した集合」なので、対象だけ入れれば対象のみ展開になる。
        _toggled.Clear();
        _toggled.Add(target);
        StateHasChanged();

        await JS.InvokeVoidAsync("scrollToElementId", $"card-{target}");
    }

    private List<CardDetail> DetailsFor(string cardId)
    {
        var q = Mo.CardDetails.Where(d => d.CardId == cardId);
        return (_sortAsc ? q.OrderBy(SortKey) : q.OrderByDescending(SortKey)).ToList();
    }

    // ── カードパネルの折りたたみ ──
    // 既定は PC・スマホとも折りたたみ。_toggled は「ユーザーが展開した集合」。
    // 月変更・カード増減でも自然に既定（折りたたみ）へ戻る。
    private readonly HashSet<string> _toggled = new();
    private bool IsCollapsed(string cardId) => !_toggled.Contains(cardId);
    private void ToggleCollapse(string cardId)
    {
        if (!_toggled.Add(cardId)) _toggled.Remove(cardId);
    }

    // ヒーローの「先月比」用：指定月の全カード利用額合計（未ロードの月は 0。月は新規作成しない）。
    private decimal CardTotalOf(string ym) =>
        Svc.State.Months.TryGetValue(ym, out var mo) ? mo.CardDetails.Sum(d => d.Amount) : 0m;

    // ── 明細の並び替え（利用日/利用先/カテゴリ/金額）。全カードパネル共通 ──
    private string _sortKey = "date";
    private bool _sortAsc = true;

    private object SortKey(CardDetail d) => _sortKey switch
    {
        "name" => d.Name,
        "category" => CategorySortKey(d.CategoryId),
        "amount" => d.Amount,
        _ => d.Date,
    };

    private void SetSort(string key)
    {
        if (_sortKey == key) _sortAsc = !_sortAsc;
        else { _sortKey = key; _sortAsc = true; }
    }

    // ラベル＋並び替え矢印をまとめて返す（@の直前が文字だとRazorがメール扱いするのを回避）
    private MarkupString SortHead(string key, string label) =>
        new(label + (_sortKey == key ? (_sortAsc ? " ▲" : " ▼") : ""));

    // カテゴリ設定の並び順（未分類・不明は末尾）
    private int CategorySortKey(string? catId) =>
        Svc.CategoryById(catId)?.SortOrder ?? int.MaxValue;

    // カテゴリ設定の色（未分類・不明は透明＝空リング）
    private string DotColor(string? catId) =>
        Svc.CategoryById(catId)?.Color ?? "transparent";

    // 手入力で利用先を確定したとき、未分類なら記憶済みルール（完全一致→前方一致）で自動分類する
    // （手動でカテゴリを選んだ行は上書きしない）。ApplyCategoryRules と同じ resolver に統一（#70）。
    private void OnNameChanged(CardDetail d)
    {
        if (string.IsNullOrEmpty(d.CategoryId))
        {
            var catId = LedgerEngine.ResolveCategory(Svc.State.CategoryRules, Svc.State.CategoryPrefixRules, d.Name);
            if (catId != null) d.CategoryId = catId;
        }
        Save();
    }

    private void Prev() { Svc.CardMonth = LedgerService.PrevYm(Svc.CardMonth); Mo = Svc.EnsureMonth(Svc.CardMonth); }
    private void Next() { Svc.CardMonth = LedgerService.NextYm(Svc.CardMonth); Mo = Svc.EnsureMonth(Svc.CardMonth); }

    private void Save() => _ = Svc.SaveAsync();

    private void OnDateChange(CardDetail d, object? v) { d.Date = v?.ToString() ?? ""; Save(); }

    // 金額変更時のみカード Debit 合計が変わるため再計算（デバウンス保存）
    private void OnAmountChanged() { Svc.RecalcCards(Svc.CardMonth); Svc.RequestSave(); }

    // ── 今月の請求額（リボ・分割で利用額≠引き落とし額のとき補正）──
    private bool HasBilled(string cardId) => Svc.CardBilledOf(Svc.CardMonth, cardId) != null;
    private decimal? BilledOf(string cardId) => Svc.CardBilledOf(Svc.CardMonth, cardId);

    // トグルON時は既定で利用額（明細合計）を初期請求額に。OFFで解除し一括払いへ戻す。
    private void ToggleBilled(string cardId, bool on, decimal used)
    {
        Svc.SetCardBilled(Svc.CardMonth, cardId, on ? used : null);
        Svc.RequestSave();
    }

    private void OnBilledChanged(string cardId, decimal v)
    {
        Svc.SetCardBilled(Svc.CardMonth, cardId, v);
        Svc.RequestSave();
    }

    private void AddDetail(string cardId)
    {
        var d = new CardDetail { CardId = cardId, Date = DateTime.Today.ToString("yyyy-MM-dd") };
        Mo.CardDetails.Add(d);
        Svc.RecalcCards(Svc.CardMonth);
        Save();
        if (IsMobile) { _editDetailId = d.Id; _isNewDetail = true; }   // スマホは作成後すぐ編集シートを開く
    }

    private void RemoveDetail(string id)
    {
        Mo.CardDetails.RemoveAll(d => d.Id == id);
        Svc.RecalcCards(Svc.CardMonth);
        Save();
    }

    // ── カード明細 CSV 取込（取込ボタン→種別選択→ファイル選択。表示中の月へ・そのカードを全置換）──
    private string? ImportMessage;
    private string? _importCardId;   // 取込対象カード（種別選択ダイアログ表示中は非null）

    private void OpenImport(string cardId) => _importCardId = cardId;

    private async Task OnCsvSelected(InputFileChangeEventArgs e, CardCsvFormat format)
    {
        var cardId = _importCardId;
        var file = e.File;
        _importCardId = null;   // 種別選択ダイアログを閉じる
        if (cardId == null || file == null) return;
        try
        {
            using var stream = file.OpenReadStream(maxAllowedSize: 5_000_000);
            using var ms = new MemoryStream();
            await stream.CopyToAsync(ms);
            var bytes = ms.ToArray();
            var spec = CardCsvParser.Specs[format];
            // PayPay と楽天は UTF-8(BOM可)、その他(JCB/三井住友/au PAY)は Shift-JIS。種別ごとにデコードを切り替える。
            bool hasBom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
            var text = spec.IsUtf8
                ? System.Text.Encoding.UTF8.GetString(hasBom ? bytes[3..] : bytes)
                : await JS.InvokeAsync<string>("decodeShiftJis", bytes);

            var parsed = CardCsvParser.Parse(format, text, cardId);
            Svc.ApplyCategoryRules(parsed);   // 記憶済みの店名→カテゴリを自動適用

            // リボ/分割で過去月に既出の明細（再掲）は除外し、二重計上を防ぐ
            var (kept, excluded) = Svc.DedupAgainstEarlierMonths(Svc.CardMonth, cardId, parsed);

            // 全置換：このカードの当月明細を消して入れ直す
            Mo.CardDetails.RemoveAll(d => d.CardId == cardId);
            Mo.CardDetails.AddRange(kept);
            Svc.RecalcCards(Svc.CardMonth);
            Save();

            var name = Svc.CardById(cardId)?.Name;
            var label = LedgerService.Label(Svc.CardMonth);
            ImportMessage = excluded > 0
                ? $"「{name}」に {spec.Label} の明細 {kept.Count} 件を取り込みました（{label}・全置換／過去月と重複の {excluded} 件を除外）"
                : $"「{name}」に {spec.Label} の明細 {kept.Count} 件を取り込みました（{label}・全置換）";

            await OpenBulkWithAutoClassifyIfNeeded(cardId);
        }
        catch (Exception ex)
        {
            ImportMessage = $"取込に失敗しました: {ex.Message}";
        }
    }

    // ── カード明細スクショ読み取り（Claude Vision）。当月へ増分追加（CSVと違い全置換しない）──
    // X(旧Twitter)風：選択/貼り付けした画像をプレビューで溜め置き（ステージング）し、
    // 「読み取り開始」でまとめて読み取る。複数回の貼り付け・追加選択ができる。
    private string? _shotCardId;            // スクショ取込対象カード（ダイアログ表示中は非null）
    private ElementReference _shotInput;    // 複数選択ファイル input
    private bool _shotBusy;                 // 読み取り中（多重実行・閉じる操作を抑止）
    private int _shotTotal, _shotDone;      // 進捗表示用
    private DotNetObjectReference<CardTab>? _shotRef;   // 貼り付けコールバック用
    private readonly List<ProcessedImage> _shotStaged = new();   // 溜め置き中の画像
    private const int ShotMaxDim = 1600;    // 長辺の上限（縮小して本文上限内＋トークン削減）
    private const double ShotQuality = 0.85;
    private const int ShotMaxCount = 10;    // 一度に読み取れる枚数の上限

    private async Task OpenShot(string cardId)
    {
        _shotCardId = cardId;
        _shotBusy = false; _shotTotal = 0; _shotDone = 0;
        _shotStaged.Clear();
        if (!IsMobile)   // PC は Ctrl+V 貼り付けを購読（スマホは貼り付け非対応）
        {
            _shotRef ??= DotNetObjectReference.Create(this);
            await JS.InvokeVoidAsync("cardImage.attachPaste", _shotRef, ShotMaxDim, ShotQuality);
        }
    }

    private async Task CloseShot()
    {
        if (_shotBusy) return;
        if (!IsMobile) await JS.InvokeVoidAsync("cardImage.detachPaste");
        _shotCardId = null;
        _shotStaged.Clear();
    }

    // ファイル選択（複数可）→ JS で縮小 → ステージングへ追加
    private async Task OnShotFilesSelected()
    {
        if (_shotCardId == null || _shotBusy) return;
        var imgs = await JS.InvokeAsync<ProcessedImage[]>("cardImage.fromInput", _shotInput, ShotMaxDim, ShotQuality);
        AddToStaging(imgs);
    }

    // Ctrl+V 貼り付け（JS から呼ばれる）→ ステージングへ追加
    [JSInvokable]
    public Task OnPastedImages(ProcessedImage[] imgs)
    {
        if (_shotCardId == null || _shotBusy) return Task.CompletedTask;
        AddToStaging(imgs);
        return Task.CompletedTask;
    }

    // 縮小済み画像を溜め置きに加える（上限 ShotMaxCount まで。超過分は捨てて通知）。
    private void AddToStaging(ProcessedImage[] imgs)
    {
        if (imgs == null || imgs.Length == 0) return;
        int space = ShotMaxCount - _shotStaged.Count;
        int added = 0;
        foreach (var im in imgs)
        {
            if (added >= space) break;
            _shotStaged.Add(im);
            added++;
        }
        ImportMessage = added < imgs.Length
            ? $"画像は一度に最大 {ShotMaxCount} 枚までです（{imgs.Length - added} 枚は追加できませんでした）"
            : null;
        StateHasChanged();
    }

    // プレビュー用の data URL（縮小済み base64 をそのまま表示）。
    private static string ThumbSrc(ProcessedImage im) => $"data:{im.MediaType};base64,{im.Data}";

    private void RemoveStaged(int index)
    {
        if (_shotBusy) return;
        if (index >= 0 && index < _shotStaged.Count) _shotStaged.RemoveAt(index);
    }

    // 溜め置きした画像をまとめて読み取る。
    private async Task StartShotRead()
    {
        if (_shotCardId == null || _shotBusy || _shotStaged.Count == 0) return;
        await ProcessShotImages(_shotStaged.ToArray());
    }

    // 各画像を /api/extract-card で読み取り、当月へ増分追加する。
    private async Task ProcessShotImages(ProcessedImage[] imgs)
    {
        var cardId = _shotCardId;
        if (cardId == null || imgs == null || imgs.Length == 0) return;

        _shotBusy = true; _shotTotal = imgs.Length; _shotDone = 0; StateHasChanged();

        var all = new List<CardDetail>();
        string? error = null;
        try
        {
            foreach (var im in imgs)   // 1枚ずつ呼んで集約
            {
                all.AddRange(await Store.ExtractCardImageAsync(cardId, im.Data, im.MediaType));
                _shotDone++; StateHasChanged();
            }
        }
        catch (AccessPendingException) { error = "アクセス承認待ちのため利用できません。"; }
        catch (Exception ex) { error = $"スクショの読み取りに失敗しました: {ex.Message}"; }

        if (error != null)
        {
            _shotBusy = false; _shotCardId = null; _shotStaged.Clear(); ImportMessage = error;
            if (!IsMobile) await JS.InvokeVoidAsync("cardImage.detachPaste");
            StateHasChanged();
            return;
        }

        // 当月へ増分追加：カテゴリ自動分類 → 過去月の重複（再掲）除外 → 当月の完全一致を除外 → 追加
        foreach (var r in all) r.CardId = cardId;
        Svc.ApplyCategoryRules(all);
        var (kept, excludedEarlier) = Svc.DedupAgainstEarlierMonths(Svc.CardMonth, cardId, all);

        int excludedHere = 0;
        var toAdd = new List<CardDetail>();
        foreach (var r in kept)
        {
            bool dup = Mo.CardDetails.Any(d => d.CardId == cardId && d.Date == r.Date && d.Name == r.Name && d.Amount == r.Amount)
                       || toAdd.Any(d => d.Date == r.Date && d.Name == r.Name && d.Amount == r.Amount);
            if (dup) { excludedHere++; continue; }   // 再実行・複数枚の重複追加を防ぐ
            toAdd.Add(r);
        }

        Mo.CardDetails.AddRange(toAdd);
        Svc.RecalcCards(Svc.CardMonth);
        Save();

        var name = Svc.CardById(cardId)?.Name;
        var label = LedgerService.Label(Svc.CardMonth);
        int totalExcluded = excludedEarlier + excludedHere;
        ImportMessage = totalExcluded > 0
            ? $"「{name}」にスクショから明細 {toAdd.Count} 件を追加しました（{label}・{_shotTotal} 枚／重複 {totalExcluded} 件を除外）"
            : $"「{name}」にスクショから明細 {toAdd.Count} 件を追加しました（{label}・{_shotTotal} 枚）";

        _shotBusy = false; _shotCardId = null; _shotStaged.Clear();
        if (!IsMobile) await JS.InvokeVoidAsync("cardImage.detachPaste");
        StateHasChanged();

        await OpenBulkWithAutoClassifyIfNeeded(cardId);
    }

    public void Dispose()
    {
        _shotRef?.Dispose();
        if (_scrollLocked) _ = JS.InvokeVoidAsync("moneyboardViewport.setBodyScrollLock", false);
        Overlay.SetOpen(nameof(CardTab), false);
    }

    public sealed class ProcessedImage
    {
        public string Data { get; set; } = "";          // base64（data: プレフィックス無し）
        public string MediaType { get; set; } = "image/jpeg";
    }

    // ── 一括カテゴリ（利用先ごと・当月適用＋ルール記憶）──
    private const string KeepSentinel = "__keep__";
    private bool ShowBulk;
    private record StoreGroup(string Store, int Count, decimal Total);
    private List<StoreGroup> BulkGroups = new();
    private Dictionary<string, string> BulkSelection = new();
    // 明細の実データに対応する選択（開いた時点。前方一致ルールの操作で明細を書き換えたら取り直す）。
    // カード絞り込み時、触っていない利用先で全体共通の CategoryRules を変えないための比較用（#181）。
    private Dictionary<string, string> _bulkInitialSelection = new();

    // 対象カード（null=当月の全カード）。取込後の自動オープンは取り込んだカードの明細に絞る（#181）。
    // ダイアログ内で明細を参照・書き換える箇所はすべて BulkScopeDetails を通し、件数・適用範囲を揃える。
    private string? _bulkCardId;
    private IEnumerable<CardDetail> BulkScopeDetails =>
        _bulkCardId == null ? Mo.CardDetails : Mo.CardDetails.Where(d => d.CardId == _bulkCardId);
    private string? BulkCardName => _bulkCardId == null ? null : Svc.CardById(_bulkCardId)?.Name;
    // 注意書き・前方一致の完了メッセージで使う対象明細の呼び方
    private string BulkScopeLabel => _bulkCardId != null ? "このカードの当月の明細" : "当月の明細";

    // タブ型レイアウト（#71）：「利用先で設定」／「前方一致ルール」。既定は利用先タブ。
    private string _bulkActiveTab = "store";

    // 前方一致ルールタブの戻り導線用：未分類の明細が1件でも残っている利用先数。
    // BulkSelection（ダイアログの未適用選択）ではなく実データ（BulkScopeDetails）基準で数える。
    // BulkSelection だけを見ると、一部だけ分類済み・一部未分類な「混在」利用先（KeepSentinel）が
    // 抜け落ち、未分類が残っているのに戻り導線が消えてしまう。
    private int UnclassifiedStoreCount =>
        BulkGroups.Count(g => BulkScopeDetails.Any(d => d.Name == g.Store && string.IsNullOrEmpty(d.CategoryId)));

    // 複数の利用先を選んでまとめて同じカテゴリを設定する（チェック＋一括設定）
    private const string AllFilter = "__all__";
    private HashSet<string> _bulkChecked = new();
    private string _batchCat = "";          // 一括設定で選ぶカテゴリ（""=未分類）
    private string _bulkCatFilter = AllFilter;   // 表示の絞り込み（カテゴリ。AllFilter=すべて）
    private bool _bulkDirty;                // 未適用の変更があるか（キャンセル時の警告用）
    private bool _bulkConfirmCancel;

    // カテゴリで絞り込んだ表示用の利用先一覧（チェック状態はフィルターと独立に保持）
    private List<StoreGroup> DisplayedBulkGroups =>
        _bulkCatFilter == AllFilter
            ? BulkGroups
            : BulkGroups.Where(g => BulkSelection.GetValueOrDefault(g.Store, KeepSentinel) == _bulkCatFilter).ToList();

    private bool AllChecked => DisplayedBulkGroups.Count > 0 && DisplayedBulkGroups.All(g => _bulkChecked.Contains(g.Store));
    private void ToggleAll()
    {
        var disp = DisplayedBulkGroups;
        if (disp.All(g => _bulkChecked.Contains(g.Store)))
            foreach (var g in disp) _bulkChecked.Remove(g.Store);
        else
            foreach (var g in disp) _bulkChecked.Add(g.Store);
    }
    private void ToggleBulkCheck(string store)
    {
        if (!_bulkChecked.Remove(store)) _bulkChecked.Add(store);
    }
    // 行ごとのカテゴリ変更（未適用の編集として記録）
    private void SetRowCategory(string store, string? val)
    {
        BulkSelection[store] = val ?? KeepSentinel;
        _bulkDirty = true;
    }
    // チェックした利用先に _batchCat をまとめて設定し、設定後はチェックを外す
    private void ApplyBatchToChecked()
    {
        foreach (var store in _bulkChecked)
            BulkSelection[store] = _batchCat;
        _bulkChecked.Clear();
        _bulkDirty = true;
    }

    // キャンセル/オーバーレイ閉じ：未適用の編集があれば破棄確認を出す
    private void RequestCloseBulk()
    {
        if (_bulkDirty) _bulkConfirmCancel = true;
        else ShowBulk = false;
    }
    private void DiscardBulk() { _bulkConfirmCancel = false; ShowBulk = false; }
    private void KeepEditingBulk() => _bulkConfirmCancel = false;

    private void OpenBulk(string? cardId)
    {
        _bulkCardId = cardId;
        BulkGroups = BulkScopeDetails
            .GroupBy(d => d.Name)
            .Select(g => new StoreGroup(g.Key, g.Count(), g.Sum(d => d.Amount)))
            .ToList();

        _bulkChecked.Clear();
        _batchCat = "";
        _bulkCatFilter = AllFilter;
        _bulkDirty = false;
        _bulkConfirmCancel = false;
        _bulkAiMessage = null;
        _bulkActiveTab = "store";
        _prefixMessage = null;
        _prefixMessageIsError = false;
        _prefixRenameError = null;
        BulkSelection = new();
        foreach (var g in BulkGroups)
            BulkSelection[g.Store] = SelectionFromDetails(g.Store);
        _bulkInitialSelection = new(BulkSelection);
        SortBulk();   // BulkSelection 構築後に現在の並び順（既定は金額降順）を適用
        ShowBulk = true;
    }

    // 当該店名の明細カテゴリが揃っていればそのカテゴリ、混在なら「変更しない」
    private string SelectionFromDetails(string store)
    {
        var cats = BulkScopeDetails.Where(d => d.Name == store)
            .Select(d => d.CategoryId ?? "").Distinct().ToList();
        return cats.Count == 1 ? cats[0] : KeepSentinel;
    }

    // ── 一括ダイアログの並び替え（利用先/件数/金額）。既定は金額の降順 ──
    private string _bulkSort = "total";
    private bool _bulkAsc = false;

    private void SetBulkSort(string key)
    {
        if (_bulkSort == key) _bulkAsc = !_bulkAsc;
        else { _bulkSort = key; _bulkAsc = true; }   // 初回クリックは昇順で統一
        SortBulk();
    }

    private void SortBulk()
    {
        Func<StoreGroup, object> key = _bulkSort switch
        {
            "store" => g => g.Store,
            "count" => g => g.Count,
            "category" => g => CategorySortKey(BulkSelection.GetValueOrDefault(g.Store)),
            _ => g => g.Total,
        };
        BulkGroups = (_bulkAsc ? BulkGroups.OrderBy(key) : BulkGroups.OrderByDescending(key)).ToList();
    }

    private MarkupString BulkHead(string key, string label) =>
        new(label + (_bulkSort == key ? (_bulkAsc ? " ▲" : " ▼") : ""));

    // 取込（CSV・AIスクショ読取）後、取り込んだカードに未分類の明細が残っていれば、そのカードに絞って
    // 一括カテゴリ画面を自動オープンし、そのままAI分類まで自動実行する（適用はユーザーが確認して押す＝レビュー必須は維持。#27・#181）。
    private async Task OpenBulkWithAutoClassifyIfNeeded(string cardId)
    {
        if (!Mo.CardDetails.Any(d => d.CardId == cardId && string.IsNullOrEmpty(d.CategoryId))) return;
        OpenBulk(cardId);
        await ClassifyWithAi();
    }

    // ── AIで分類（カテゴリ自動推定・C案・#27）── 未分類の利用先だけを Claude に一括分類させ、
    // 一括カテゴリの選択欄へ提案として反映する（確定はユーザーが「適用」を押した時のみ＝レビュー必須）。
    private bool _classifyBusy;
    private string? _bulkAiMessage;

    private async Task ClassifyWithAi()
    {
        if (_classifyBusy) return;
        var targets = BulkGroups.Where(g => BulkSelection.GetValueOrDefault(g.Store) == "")
            .Select(g => g.Store).ToList();
        if (targets.Count == 0)
        {
            _bulkAiMessage = "未分類の利用先はありません。";
            return;
        }

        _classifyBusy = true; _bulkAiMessage = null; StateHasChanged();
        try
        {
            var result = await Store.ClassifyCategoriesAsync(targets, Svc.State.Categories);
            int applied = 0;
            foreach (var (store, catId) in result)
            {
                if (!BulkSelection.ContainsKey(store)) continue;   // 対象外の店名は無視
                BulkSelection[store] = catId;
                applied++;
            }
            if (applied > 0) { _bulkDirty = true; SortBulk(); }
            _bulkAiMessage = applied > 0
                ? $"{applied} / {targets.Count} 件の利用先を分類しました（内容を確認して「適用」を押してください）"
                : "分類できる利用先がありませんでした（確信が持てない店名はそのまま残しています）";
        }
        catch (AccessPendingException) { _bulkAiMessage = "アクセス承認待ちのため利用できません。"; }
        catch (Exception ex) { _bulkAiMessage = $"AIでの分類に失敗しました: {ex.Message}"; }
        finally { _classifyBusy = false; StateHasChanged(); }
    }

    private void ApplyBulk()
    {
        foreach (var g in BulkGroups)
        {
            var sel = BulkSelection.GetValueOrDefault(g.Store, KeepSentinel);
            if (sel == KeepSentinel) continue;   // 変更しない
            // カード絞り込み時（#181）は、明細の実データから選択が変わっていない利用先を飛ばす。初期選択はこのカードの
            // 明細だけから作るため、他カードと食い違う値（このカードでは全件未分類／別カテゴリ）のまま全体共通の
            // CategoryRules を消したり上書きしたりしないため。明細側も初期選択と同値なので書き換え不要。
            if (_bulkCardId != null && sel == _bulkInitialSelection.GetValueOrDefault(g.Store)) continue;

            foreach (var d in BulkScopeDetails.Where(d => d.Name == g.Store))
                d.CategoryId = string.IsNullOrEmpty(sel) ? null : sel;

            // 店名→カテゴリのルールを記憶（未分類選択時は削除）。
            // キーは NormalizeStore（全角半角/空白正規化）済みで保存し、表記ゆれ違いのルール分裂を防ぐ（#27）。
            var key = LedgerEngine.NormalizeStore(g.Store);
            if (string.IsNullOrEmpty(sel))
                Svc.State.CategoryRules.Remove(key);
            else if (LedgerEngine.ResolveCategoryByPrefix(Svc.State.CategoryPrefixRules, key) == sel)
                // 前方一致ルールで既に同カテゴリへ解決されるため、完全一致ルールとしては保存しない
                // （増加抑止・#70）。以前の完全一致ルールが残っていれば併せて削除する。
                Svc.State.CategoryRules.Remove(key);
            else
                Svc.State.CategoryRules[key] = sel;
        }
        _bulkDirty = false;
        ShowBulk = false;
        Save();
    }

    // ── 前方一致カテゴリルール（プレフィックス・#70）──
    // ETC通行料金のように区間ごとに店名が変わる明細を、共通の接頭辞でまとめて分類する。
    // 完全一致（BulkSelection・ApplyBulk）とは独立に、追加・削除した時点で即保存する。
    private string _newPrefixText = "";
    private string _newPrefixCat = "";
    private string? _prefixMessage;
    private bool _prefixMessageIsError;

    private List<KeyValuePair<string, string>> PrefixRulesOrdered =>
        Svc.State.CategoryPrefixRules.OrderBy(kv => kv.Key).ToList();

    // 登録前プレビュー：現在の月の明細のうち、この前方一致に該当する件数
    // （追加後の完了メッセージ「当月の明細 N 件を分類しました」と母数を一致させる＝利用先件数ではなく明細行数）。
    private int PrefixPreviewCount(string prefixKey) =>
        BulkGroups.Where(g => LedgerEngine.NormalizeStore(g.Store).StartsWith(prefixKey, StringComparison.OrdinalIgnoreCase))
            .Sum(g => g.Count);

    private int NewPrefixPreviewCount =>
        NormalizedNewPrefix.Length >= 2 ? PrefixPreviewCount(NormalizedNewPrefix) : 0;

    private string NormalizedNewPrefix => LedgerEngine.NormalizeStore(_newPrefixText).ToLowerInvariant();

    // 追加フォーム下の固定スロットに出す文言。メッセージ（エラー/完了）> プレビュー件数 の優先。
    // 位置を固定してレイアウトが左右/上下にずれないようにする。
    private string PrefixStatusText => _prefixMessage
        ?? (NormalizedNewPrefix.Length >= 2 ? $"現在 {NewPrefixPreviewCount} 件が該当" : "");

    // 入力のたびに前回のメッセージを消し、プレビュー件数へ切り替える（メッセージが残り続けるのを防ぐ）。
    private void OnPrefixTextChanged(ChangeEventArgs e)
    {
        _newPrefixText = e.Value?.ToString() ?? "";
        _prefixMessage = null;
    }

    private void AddPrefixRule()
    {
        _prefixRenameError = null;   // 別行の改名エラーが無関係な追加操作の後まで残らないようにする
        var key = NormalizedNewPrefix;
        if (key.Length < 2) { _prefixMessage = "前方一致は2文字以上で入力してください。"; _prefixMessageIsError = true; return; }
        if (string.IsNullOrEmpty(_newPrefixCat)) { _prefixMessage = "カテゴリを選択してください。"; _prefixMessageIsError = true; return; }

        var (covered, classified) = CommitPrefixRule(key, _newPrefixCat);

        _prefixMessageIsError = false;
        _prefixMessage = PrefixResultMessage("ルールを追加", covered, classified);
        _newPrefixText = "";
        _newPrefixCat = "";
        Save();
    }

    // AddPrefixRule / RenamePrefixRule 共通の完了メッセージ生成（「ルールを追加」/「文字列を変更」部分だけ差し替え）。
    private string PrefixResultMessage(string action, int covered, int classified) => (covered, classified) switch
    {
        (0, 0) => $"前方一致{action}しました",
        (0, > 0) => $"前方一致{action}しました（{BulkScopeLabel} {classified} 件を分類しました）",
        (> 0, 0) => $"前方一致{action}しました（重複する完全一致ルール {covered} 件を整理しました）",
        _ => $"前方一致{action}しました（重複する完全一致ルール {covered} 件を整理・{BulkScopeLabel} {classified} 件を分類しました）",
    };

    // key（前方一致文字列・正規化済み）を categoryId で登録し、以下を行う共通処理（追加・改名で共有）：
    // ①この prefix に包含され同一カテゴリを指す完全一致ルールの削除（重複整理・増加抑止）
    // ②当月の未分類明細のうち該当するものへの即時分類（BulkSelection も合わせて更新）。
    private (int Covered, int Classified) CommitPrefixRule(string key, string catId)
    {
        Svc.State.CategoryPrefixRules[key] = catId;

        var covered = LedgerEngine.ExactRulesCoveredByPrefix(Svc.State.CategoryRules, key, catId);
        foreach (var k in covered) Svc.State.CategoryRules.Remove(k);

        int classified = 0;
        foreach (var g in BulkGroups)
        {
            if (BulkSelection.GetValueOrDefault(g.Store) != "") continue;   // 未分類の店名のみ対象
            var resolvedCat = LedgerEngine.ResolveCategory(Svc.State.CategoryRules, Svc.State.CategoryPrefixRules, g.Store);
            if (resolvedCat == null) continue;

            foreach (var d in BulkScopeDetails.Where(d => d.Name == g.Store && string.IsNullOrEmpty(d.CategoryId)))
                d.CategoryId = resolvedCat;
            BulkSelection[g.Store] = resolvedCat;
            _bulkInitialSelection[g.Store] = SelectionFromDetails(g.Store);
            classified += g.Count;
        }
        if (classified > 0) SortBulk();

        return (covered.Count, classified);
    }

    private void RemovePrefixRule(string key)
    {
        if (_prefixRenameError?.Key == key) _prefixRenameError = null;
        Svc.State.CategoryPrefixRules.Remove(key);
        Save();
    }

    // 既存ルールのカテゴリ変更（編集）。削除は別ボタンで行うため空選択は無視する。
    private void EditPrefixRuleCategory(string key, string? catId)
    {
        if (string.IsNullOrEmpty(catId)) return;
        Svc.State.CategoryPrefixRules[key] = catId;
        Save();
    }

    // 前方一致文字列そのものの改名（削除→再作成と等価だが、既存のカテゴリ設定はそのまま引き継ぐ）。
    // 他のどこからも prefix 文字列自体を参照していない（CardDetail.CategoryId は既に確定済みのID）ため、
    // 改名しても過去に分類済みの明細には影響しない。
    private (string Key, string Message)? _prefixRenameError;

    private void RenamePrefixRule(string oldKey, string? newText)
    {
        _prefixRenameError = null;
        var newKey = LedgerEngine.NormalizeStore(newText ?? "").ToLowerInvariant();
        if (newKey == oldKey) return;   // 変更なし

        if (newKey.Length < 2)
        {
            _prefixRenameError = (oldKey, "前方一致は2文字以上で入力してください。");
            return;
        }
        if (Svc.State.CategoryPrefixRules.ContainsKey(newKey))
        {
            _prefixRenameError = (oldKey, "その前方一致文字列はすでに登録されています。");
            return;
        }

        var catId = Svc.State.CategoryPrefixRules[oldKey];
        Svc.State.CategoryPrefixRules.Remove(oldKey);

        // 旧prefixで分類され、新prefixではもうカバーされなくなる利用先を再解決する。
        // 何もしないと「表示上は分類済みだが、そのカテゴリを再現するルールがもう存在しない」
        // 状態になり、次回の取込で未分類に戻って見える（永続状態と表示の乖離）。
        // 対象は「このルールの適用結果とみて矛盾しない（BulkSelection==catId）」店名のみに限定し、
        // 混在（KeepSentinel）や手動で別カテゴリへ上書きした店名は触らない。
        foreach (var g in BulkGroups)
        {
            if (BulkSelection.GetValueOrDefault(g.Store) != catId) continue;
            var norm = LedgerEngine.NormalizeStore(g.Store);
            var stillCovered = norm.StartsWith(newKey, StringComparison.OrdinalIgnoreCase);
            if (!norm.StartsWith(oldKey, StringComparison.OrdinalIgnoreCase) || stillCovered) continue;

            var resolved = LedgerEngine.ResolveCategory(Svc.State.CategoryRules, Svc.State.CategoryPrefixRules, g.Store);
            foreach (var d in BulkScopeDetails.Where(d => d.Name == g.Store))
                d.CategoryId = resolved;
            BulkSelection[g.Store] = resolved ?? "";
            _bulkInitialSelection[g.Store] = SelectionFromDetails(g.Store);
        }

        var (covered, classified) = CommitPrefixRule(newKey, catId);

        _prefixMessageIsError = false;
        _prefixMessage = PrefixResultMessage("文字列を変更", covered, classified);
        Save();
    }
}
