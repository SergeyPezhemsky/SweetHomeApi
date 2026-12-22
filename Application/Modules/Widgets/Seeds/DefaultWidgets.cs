namespace Application.Modules.Widgets.Seeds;

public static class DefaultMainWidgets
{
    public static List<MainWidget> GetDefaultWidgets(string userId)
    {
        return new List<MainWidget>
        {
            new MainWidget
            {
                Id = Guid.NewGuid().ToString(),
                Alias = "home",
                Order = 1,
                Name = "Дом",
                Icon = "home",
                Size = 1,
                Hide = false,
                UserId = userId
            },
            new MainWidget
            {
                Id = Guid.NewGuid().ToString(),
                Alias = "movies",
                Order = 2,
                Name = "Кино",
                Icon = "movie",
                Size = 2,
                Hide = false,
                UserId = userId
            },
            new MainWidget
            {
                Id = Guid.NewGuid().ToString(),
                Alias = "books",
                Order = 3,
                Name = "Книги",
                Icon = "book",
                Size = 1,
                Hide = false,
                UserId = userId
            },
            new MainWidget
            {
                Id = Guid.NewGuid().ToString(),
                Alias = "trips",
                Order = 4,
                Name = "Путешествия",
                Icon = "public",
                Size = 1,
                Hide = false,
                UserId = userId
            },
            CreateCoinsWidget(userId, 6),
            new MainWidget
            {
                Id = Guid.NewGuid().ToString(),
                Alias = "health",
                Order = 7,
                Name = "Здоровье",
                Icon = "health_and_safety",
                Size = 3,
                Hide = false,
                UserId = userId
            },
            CreateWardrobeWidget(userId, 8),
            CreateFinanceWidget(userId, 9),
            CreateProductsWidget(userId, 10)
        };
    }

    public const string CoinsAlias = "coins";
    public const string WardrobeAlias = "wardrobe";
    public const string FinanceAlias = "finance";
    public const string ProductsAlias = "products";

    /// <summary>
    /// Виджеты, которые появились после первых регистраций и должны быть добавлены существующим пользователям.
    /// </summary>
    public static IReadOnlyList<string> BackfilledAliases { get; } = [WardrobeAlias, FinanceAlias, CoinsAlias, ProductsAlias];

    public static MainWidget? CreateBackfilledWidget(string alias, string userId, int order)
    {
        return alias switch
        {
            WardrobeAlias => CreateWardrobeWidget(userId, order),
            FinanceAlias => CreateFinanceWidget(userId, order),
            CoinsAlias => CreateCoinsWidget(userId, order),
            ProductsAlias => CreateProductsWidget(userId, order),
            _ => null
        };
    }

    private static MainWidget CreateProductsWidget(string userId, int order) => new()
    {
        Id = Guid.NewGuid().ToString(),
        Alias = ProductsAlias,
        Order = order,
        Name = "Продукты",
        Icon = "restaurant_menu",
        Size = 2,
        Hide = false,
        UserId = userId
    };

    private static MainWidget CreateCoinsWidget(string userId, int order) => new()
    {
        Id = Guid.NewGuid().ToString(),
        Alias = CoinsAlias,
        Order = order,
        Name = "Монеты",
        Icon = "toll",
        Size = 3,
        Hide = false,
        UserId = userId
    };

    private static MainWidget CreateWardrobeWidget(string userId, int order)
    {
        return new MainWidget
        {
            Id = Guid.NewGuid().ToString(),
            Alias = WardrobeAlias,
            Order = order,
            Name = "Гардероб",
            Icon = "checkroom",
            Size = 2,
            Hide = false,
            UserId = userId
        };
    }

    private static MainWidget CreateFinanceWidget(string userId, int order)
    {
        return new MainWidget
        {
            Id = Guid.NewGuid().ToString(),
            Alias = FinanceAlias,
            Order = order,
            Name = "Финансы",
            Icon = "account_balance_wallet",
            Size = 2,
            Hide = false,
            UserId = userId
        };
    }
}
