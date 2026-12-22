namespace Application.Modules.Finance;

public class FinanceService(
    IFinanceRepository repository,
    IFinanceRecognitionQueue? recognitionQueue = null,
    TimeProvider? timeProvider = null) : IFinanceService
{
    /// <summary>Сырой ответ модели храним для отладки, но не безгранично.</summary>
    public const int MaxRawResponseLength = 64 * 1024;

    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;

    public bool RecognitionEnabled => recognitionQueue?.IsEnabled == true;

    /// <summary>Текущее время с точностью PostgreSQL (микросекунды): ответы POST/PUT совпадают с последующими GET.</summary>
    private DateTime UtcNow
    {
        get
        {
            var now = _time.GetUtcNow().UtcDateTime;
            return new DateTime(now.Ticks - now.Ticks % 10, DateTimeKind.Utc);
        }
    }

    public async Task<FinanceReceipt> UploadReceiptAsync(string userId, byte[] data, string contentType, DateOnly purchasedOnFallback)
    {
        var now = UtcNow;
        var enabled = RecognitionEnabled;
        var receipt = new FinanceReceipt
        {
            Id = Guid.NewGuid().ToString(),
            UserId = userId,
            Source = FinanceReceiptSource.PHOTO,
            Status = enabled ? FinanceReceiptStatus.PENDING : FinanceReceiptStatus.FAILED,
            FailureReason = enabled ? null : FinanceFailureReason.DISABLED,
            PurchasedOn = purchasedOnFallback,
            UploadedOn = purchasedOnFallback,
            Total = 0,
            Currency = FinanceDefaults.Currency,
            Category = FinanceCategory.OTHER,
            HasImage = true,
            Revision = await repository.NextRevisionAsync(),
            CreatedAt = now,
            UpdatedAt = now
        };

        await repository.AddReceiptAsync(receipt, new FinanceReceiptImage
        {
            ReceiptId = receipt.Id,
            Data = data,
            ContentType = contentType
        });

        if (enabled)
            recognitionQueue!.Enqueue(receipt.Id);

        return receipt;
    }

    public async Task<FinanceReceipt> CreateManualReceiptAsync(string userId, FinanceReceiptUpdate input)
    {
        var now = UtcNow;
        var receipt = new FinanceReceipt
        {
            Id = Guid.NewGuid().ToString(),
            UserId = userId,
            Source = FinanceReceiptSource.MANUAL,
            Status = FinanceReceiptStatus.READY,
            PurchasedOn = input.PurchasedOn,
            PurchasedTime = input.PurchasedTime,
            Tags = NormalizeTags(input.Tags),
            UploadedOn = input.PurchasedOn,
            Store = NullIfEmpty(input.Store),
            Total = Math.Round(input.Total, 2, MidpointRounding.AwayFromZero),
            Currency = input.Currency,
            Category = input.Category,
            Note = NullIfEmpty(input.Note),
            HasImage = false,
            Revision = await repository.NextRevisionAsync(),
            CreatedAt = now,
            UpdatedAt = now
        };

        await repository.AddReceiptAsync(receipt, null);
        return receipt;
    }

    public async Task<List<FinanceReceiptListEntry>> GetReceiptsAsync(string userId, FinanceMonth month, FinanceCategory? category)
    {
        var receipts = await repository.GetReceiptsAsync(userId, month.From, month.ToExclusive);
        var result = new List<FinanceReceiptListEntry>();

        foreach (var receipt in receipts
                     .OrderByDescending(x => x.PurchasedOn)
                     .ThenByDescending(x => x.PurchasedTime)
                     .ThenByDescending(x => x.CreatedAt)
                     .ThenBy(x => x.Id))
        {
            var allocation = receipt.Status == FinanceReceiptStatus.READY
                ? FinanceAllocation.Allocate(receipt)
                : [];

            decimal? categoryAmount = null;
            if (category.HasValue)
            {
                // Как в сводке: чеки в другой валюте в категории не входят — иначе суммы списка не сойдутся с ней.
                if (!IsBaseCurrency(receipt))
                    continue;

                if (!allocation.TryGetValue(category.Value, out var amount) || amount <= 0)
                    continue;
                categoryAmount = amount;
            }

            result.Add(new FinanceReceiptListEntry
            {
                Receipt = receipt,
                CategoryAmount = categoryAmount,
                TopCategories = allocation
                    .OrderByDescending(x => x.Value)
                    .ThenBy(x => x.Key)
                    .Take(3)
                    .Select(x => x.Key)
                    .ToList()
            });
        }

        return result;
    }

    public Task<FinanceReceipt?> GetReceiptAsync(string userId, string receiptId)
    {
        return repository.GetReceiptAsync(userId, receiptId);
    }

    public async Task<FinanceReceipt?> UpdateReceiptAsync(string userId, string receiptId, FinanceReceiptUpdate update)
    {
        var existing = await repository.GetReceiptAsync(userId, receiptId);
        if (existing is null)
            return null;

        var now = UtcNow;
        var previous = existing.Items.ToDictionary(x => x.Id);
        var learned = new Dictionary<string, FinanceCategory>();
        var items = new List<FinanceReceiptItem>();

        foreach (var input in update.Items)
        {
            var source = FinanceCategorySource.USER;
            if (input.Id is not null && previous.TryGetValue(input.Id, out var old))
            {
                if (old.Category == input.Category)
                {
                    source = old.CategorySource;
                }
                else if (FinanceItemKey.Of(input.Name) is { } key)
                {
                    // Пользователь поправил категорию — запоминаем на будущее (последняя правка выигрывает).
                    learned[key] = input.Category;
                }
            }

            items.Add(new FinanceReceiptItem
            {
                Id = Guid.NewGuid().ToString(),
                ReceiptId = receiptId,
                Position = items.Count,
                Name = input.Name.Trim(),
                Quantity = input.Quantity,
                Price = input.Price,
                Amount = Math.Round(input.Amount, 2, MidpointRounding.AwayFromZero),
                Category = input.Category,
                CategorySource = source
            });
        }

        update.Tags = update.Tags is null ? existing.Tags : NormalizeTags(update.Tags);
        update.Store = NullIfEmpty(update.Store);
        update.Note = NullIfEmpty(update.Note);
        update.Total = Math.Round(update.Total, 2, MidpointRounding.AwayFromZero);

        var revision = await repository.NextRevisionAsync();
        if (!await repository.ReplaceReceiptAsync(userId, receiptId, update, items, revision, now))
            return null;

        if (learned.Count > 0)
            await repository.UpsertRulesAsync(userId, learned, now);

        return await repository.GetReceiptAsync(userId, receiptId);
    }

    public Task<bool> DeleteReceiptAsync(string userId, string receiptId)
    {
        return repository.DeleteReceiptAsync(userId, receiptId);
    }

    public async Task<FinanceOperationResult<FinanceReceipt>> RecognizeAgainAsync(string userId, string receiptId)
    {
        var existing = await repository.GetReceiptAsync(userId, receiptId);
        if (existing is null)
            return FinanceOperationResult<FinanceReceipt>.Fail(FinanceOperationStatus.NotFound);
        if (existing.Source == FinanceReceiptSource.BANK_SCREENSHOT)
            return FinanceOperationResult<FinanceReceipt>.Fail(FinanceOperationStatus.AlreadyImported);
        if (!existing.HasImage)
            return FinanceOperationResult<FinanceReceipt>.Fail(FinanceOperationStatus.NoImage);
        if (!RecognitionEnabled)
            return FinanceOperationResult<FinanceReceipt>.Fail(FinanceOperationStatus.Disabled);

        var status = await repository.MarkPendingAsync(userId, receiptId, await repository.NextRevisionAsync(), UtcNow);
        if (status != FinanceOperationStatus.Ok)
            return FinanceOperationResult<FinanceReceipt>.Fail(status);

        recognitionQueue!.Enqueue(receiptId);
        var receipt = await repository.GetReceiptAsync(userId, receiptId);
        return receipt is null
            ? FinanceOperationResult<FinanceReceipt>.Fail(FinanceOperationStatus.NotFound)
            : FinanceOperationResult<FinanceReceipt>.Ok(receipt);
    }

    public Task<FinanceReceiptImage?> GetImageAsync(string userId, string receiptId)
    {
        return repository.GetImageAsync(userId, receiptId);
    }

    public async Task<FinanceStatistics> GetStatisticsAsync(string userId, FinanceMonth month)
    {
        var dates = Enumerable.Range(-11, 12).Select(i => month.From.AddMonths(i))
            .Where(date => date.Year >= 2000).ToArray();
        var receipts = await repository.GetSpendingAsync(userId, dates[0], month.ToExclusive);
        var result = new FinanceStatistics(
            dates.Select(date => FinanceMonth.FromDate(date).ToString()).ToArray(),
            new(new decimal[dates.Length]), [], new(StringComparer.OrdinalIgnoreCase), new(new decimal[dates.Length]));

        foreach (var receipt in receipts)
        {
            var date = receipt.PurchasedOn;
            var index = (date.Year - dates[0].Year) * 12 + date.Month - dates[0].Month;
            result.Overall.Amounts[index] += receipt.Total;
            foreach (var (category, amount) in FinanceAllocation.Allocate(receipt))
                Add(result.Categories, category, index, amount);

            // У тега учитывается вся сумма чека. В общем итоге такой чек учтён ровно один раз.
            if (receipt.Tags.Length == 0)
                result.Untagged.Amounts[index] += receipt.Total;
            foreach (var tag in receipt.Tags)
                Add(result.Tags, tag, index, receipt.Total);
        }
        return result;

        void Add<TKey>(Dictionary<TKey, FinanceSeries> series, TKey key, int index, decimal amount) where TKey : notnull
        {
            if (!series.TryGetValue(key, out var values))
                series[key] = values = new FinanceSeries(new decimal[dates.Length]);
            values.Amounts[index] += amount;
        }
    }

    public async Task<FinanceMonthSummary> GetSummaryAsync(string userId, FinanceMonth month)
    {
        var previousMonth = month.Previous;
        var receipts = await repository.GetReceiptsAsync(userId, previousMonth.From, month.ToExclusive);
        var current = receipts.Where(x => x.PurchasedOn >= month.From).ToList();
        var previous = receipts.Where(x => x.PurchasedOn < month.From).ToList();

        var amounts = new Dictionary<FinanceCategory, decimal>();
        var counts = new Dictionary<FinanceCategory, int>();
        var summary = new FinanceMonthSummary { Month = month };

        foreach (var receipt in current)
        {
            switch (receipt.Status)
            {
                case FinanceReceiptStatus.PENDING:
                    summary.PendingCount++;
                    continue;
                case FinanceReceiptStatus.FAILED:
                    summary.FailedCount++;
                    continue;
            }

            if (!IsBaseCurrency(receipt))
            {
                summary.OtherCurrencyCount++;
                continue;
            }

            summary.ReceiptCount++;
            summary.Total += receipt.Total;
            foreach (var (category, amount) in FinanceAllocation.Allocate(receipt))
            {
                amounts[category] = amounts.GetValueOrDefault(category) + amount;
                counts[category] = counts.GetValueOrDefault(category) + 1;
            }
        }

        summary.PreviousTotal = previous
            .Where(x => x.Status == FinanceReceiptStatus.READY && IsBaseCurrency(x))
            .Sum(x => x.Total);
        summary.Categories = amounts
            .Where(x => x.Value > 0)
            .OrderByDescending(x => x.Value)
            .ThenBy(x => x.Key)
            .Select(x => new FinanceCategoryAmount { Category = x.Key, Amount = x.Value, ReceiptCount = counts[x.Key] })
            .ToList();
        return summary;
    }

    public async Task<bool> CompleteRecognitionAsync(FinancePendingRecognition pending, string modelResponse, string? model = null)
    {
        var (result, failure) = await EvaluateRecognitionAsync(pending, modelResponse, model);
        return result is null
            ? await FailRecognitionAsync(pending, failure!.Value, modelResponse, model)
            : await SaveRecognitionAsync(pending, result);
    }

    public Task<bool> SaveRecognitionAsync(FinancePendingRecognition pending, FinanceRecognitionBatch result) =>
        repository.CompleteRecognitionAsync(pending, result, UtcNow);

    public async Task<(FinanceRecognitionBatch? Result, FinanceFailureReason? Failure)> EvaluateRecognitionAsync(
        FinancePendingRecognition pending, string modelResponse, string? model = null)
    {
        var parsed = ReceiptRecognitionParser.ParseDocument(modelResponse);
        if (parsed is null)
            return (null, FinanceFailureReason.UNREADABLE);

        var keys = parsed.Receipts.SelectMany(receipt => receipt.Items)
            .Select(x => FinanceItemKey.Of(x.Name))
            .OfType<string>()
            .Distinct()
            .ToList();
        var rules = keys.Count > 0 ? await repository.GetRulesAsync(pending.UserId, keys) : [];

        var results = new List<FinanceRecognitionResult>(parsed.Receipts.Count);
        var latestDate = DateOnly.FromDateTime(UtcNow).AddDays(1);
        foreach (var receipt in parsed.Receipts)
        {
            var (result, failure) = BuildRecognitionResult(receipt, pending.UploadedOn, rules,
                currentDate: parsed.IsBankScreenshot ? null : pending.PurchasedOn, latestDate: latestDate);
            if (result is null)
                return (null, failure);
            results.Add(result);
        }

        return (new FinanceRecognitionBatch(results, parsed.IsBankScreenshot, Truncate(modelResponse), TruncateModel(model)), null);
    }

    public Task<bool> FailRecognitionAsync(FinancePendingRecognition pending, FinanceFailureReason reason, string? rawResponse = null,
        string? model = null)
    {
        return repository.FailRecognitionAsync(pending.ReceiptId, pending.Revision, reason, Truncate(rawResponse), TruncateModel(model), UtcNow);
    }

    private static string? TruncateModel(string? model)
    {
        return string.IsNullOrWhiteSpace(model) ? null : TextSafety.Truncate(TextSafety.Clean(model.Trim()), FinanceDefaults.MaxModelLength);
    }

    /// <summary>
    /// Превращает разобранный ответ модели в данные чека: правила пользователя важнее категорий модели,
    /// итог — из чека или сумма позиций, дата — из чека, если она правдоподобна.
    /// </summary>
    /// <param name="fallbackDate">Дата загрузки: от неё проверяется правдоподобие распознанной даты.</param>
    /// <param name="currentDate">Текущая дата чека — остаётся, если модель дату не нашла (при повторном распознавании это может быть правка пользователя).</param>
    /// <param name="latestDate">Самая поздняя допустимая дата (завтра по UTC), как и при ручном вводе.</param>
    public static (FinanceRecognitionResult? Result, FinanceFailureReason? Failure) BuildRecognitionResult(
        RecognizedReceipt? parsed,
        DateOnly fallbackDate,
        IReadOnlyDictionary<string, FinanceCategory> rules,
        DateOnly? currentDate = null,
        DateOnly? latestDate = null)
    {
        if (parsed is null)
            return (null, FinanceFailureReason.UNREADABLE);
        if (!parsed.IsReceipt)
            return (null, FinanceFailureReason.NOT_A_RECEIPT);

        var items = parsed.Items
            .Select((x, index) =>
            {
                var key = FinanceItemKey.Of(x.Name);
                var ruled = key is not null && rules.TryGetValue(key, out var category);
                return new FinanceReceiptItem
                {
                    Id = Guid.NewGuid().ToString(),
                    Position = index,
                    Name = x.Name,
                    Quantity = x.Quantity,
                    Price = x.Price,
                    Amount = x.Amount,
                    Category = ruled ? rules[key!] : x.Category,
                    CategorySource = ruled ? FinanceCategorySource.RULE : FinanceCategorySource.AI
                };
            })
            .ToList();

        var itemsSum = items.Sum(x => x.Amount);
        // Оборванный ответ без итога: сумма уцелевших позиций — лишь часть чека, выдавать её за итог нельзя.
        var total = parsed.Total ?? (!parsed.Repaired && itemsSum is > 0 and <= FinanceDefaults.MaxAmount ? itemsSum : null);
        if (total is null)
            return (null, FinanceFailureReason.UNREADABLE);

        var latest = fallbackDate.AddDays(1);
        if (latestDate is { } limit && limit < latest)
            latest = limit;
        var earliest = fallbackDate.AddYears(-3);
        var candidate = parsed.Date;
        if (candidate is null && parsed.RelativeDays is { } days)
            candidate = fallbackDate.AddDays(days);
        if (candidate is null && parsed.DateWithoutYear is { } parts)
        {
            // Берём последнее подходящее число: в январе 31.12 — прошлогодняя покупка.
            for (var year = latest.Year; year >= earliest.Year; year--)
            {
                if (parts.Day > DateTime.DaysInMonth(year, parts.Month))
                    continue;
                var dateInYear = new DateOnly(year, parts.Month, parts.Day);
                if (dateInYear <= latest)
                {
                    candidate = dateInYear;
                    break;
                }
            }
        }

        var date = candidate is { } recognized
                   && recognized <= latest
                   && recognized >= earliest
            ? recognized
            : currentDate ?? fallbackDate;

        return (new FinanceRecognitionResult
        {
            PurchasedOn = date,
            Store = parsed.Store,
            Total = total.Value,
            Currency = parsed.Currency,
            Category = FinanceAllocation.DominantCategory(items.Select(x => (x.Category, x.Amount)))
                       ?? parsed.Category
                       ?? FinanceCategory.OTHER,
            Items = items
        }, null);
    }

    private static string[] NormalizeTags(string[]? tags) => (tags ?? [])
        .Select(tag => tag.Trim().TrimStart('#').Trim())
        .Where(tag => tag.Length > 0)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();

    private static bool IsBaseCurrency(FinanceReceipt receipt)
    {
        return string.Equals(receipt.Currency, FinanceDefaults.Currency, StringComparison.OrdinalIgnoreCase);
    }

    private static string? NullIfEmpty(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private static string? Truncate(string? value)
    {
        // PostgreSQL text не хранит NUL и одиночные суррогаты; обрезаем, не разрывая суррогатную пару.
        return value is null ? null : TextSafety.Truncate(TextSafety.Clean(value, keepLineBreaks: true), MaxRawResponseLength);
    }
}
