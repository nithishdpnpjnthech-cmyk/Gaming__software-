using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Tasks;

namespace GamingCafe.LockScreen.ViewModels;

/// <summary>One menu card. The picture arrives after the menu (fetched once per version and kept while the app runs).</summary>
public sealed class FoodItemCard : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public Guid ProductId { get; init; }
    public Guid CategoryId { get; init; }
    public string Name { get; init; } = string.Empty;
    public decimal Price { get; init; }
    public string PriceText { get; init; } = string.Empty;
    public bool SoldOut { get; init; }
    public bool Available => !SoldOut;
    public string Initials => Name.Length >= 2 ? Name[..2].ToUpperInvariant() : Name.ToUpperInvariant();
    public Guid? ImageVersion { get; init; }
    private string? _picture;
    public string? Picture
    {
        get => _picture;
        set
        {
            _picture = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Picture)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasPicture)));
        }
    }
    public bool HasPicture => !string.IsNullOrEmpty(Picture);
}

public sealed record FoodCategoryChip(Guid? Id, string Name, bool Selected);
public sealed record FoodCartEntry(Guid ProductId, string Name, int Quantity, string LineText);
public sealed record FoodOrderCard(Guid Id, string Number, string Status, string StatusText, string Summary, string Total);

/// <summary>
/// "Food &amp; drinks" in the Player Hub: the menu with photos, categories and search, a cart, checkout from the wallet, and the
/// state of this session's orders. A retried checkout of the same cart reuses its request key, so nothing is ordered twice; the
/// server refuses a changed price or a sold-out item and the menu is reloaded.
/// </summary>
public sealed class CustomerFoodViewModel(ICustomerPortal portal) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    /// <summary>Raised when the kitchen moves one of this player's orders ("Your order is ready").</summary>
    public event Action<string>? OrderStatusChanged;

    private readonly Dictionary<(Guid, Guid), string> _pictures = new();
    private readonly Dictionary<Guid, int> _cart = new();
    private readonly Dictionary<Guid, string> _statuses = new();
    private List<FoodItemCard> _all = new();
    private List<(Guid Id, string Name)> _categoryList = new();
    private Guid? _category;
    private string _currency = "INR";
    private string? _key;
    private string? _keyCart;

    public const int MaxQuantity = 10;

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public ObservableCollection<FoodItemCard> Items { get; } = new();
    public ObservableCollection<FoodCategoryChip> Categories { get; } = new();
    public ObservableCollection<FoodCartEntry> Cart { get; } = new();
    public ObservableCollection<FoodOrderCard> Orders { get; } = new();

    private bool _busy; public bool Busy { get => _busy; private set => Set(ref _busy, value); }
    private bool _canOrder; public bool CanOrder { get => _canOrder; private set => Set(ref _canOrder, value); }
    private string? _message; public string? Message { get => _message; private set => Set(ref _message, value); }
    private string? _error; public string? Error { get => _error; private set => Set(ref _error, value); }
    private string _walletText = string.Empty; public string WalletText { get => _walletText; private set => Set(ref _walletText, value); }
    private string _totalText = string.Empty; public string TotalText { get => _totalText; private set => Set(ref _totalText, value); }
    private bool _hasCart; public bool HasCart { get => _hasCart; private set => Set(ref _hasCart, value); }
    private bool _hasOrders; public bool HasOrders { get => _hasOrders; private set => Set(ref _hasOrders, value); }
    private string _note = string.Empty; public string Note { get => _note; set => Set(ref _note, value ?? string.Empty); }
    private string _search = string.Empty;
    public string Search
    {
        get => _search;
        set { Set(ref _search, value ?? string.Empty); ApplyFilter(); }
    }

    public bool HasOpenOrders => _statuses.Values.Any(s => s is "NEW" or "PREPARING" or "READY");
    public decimal CartTotal => _cart.Sum(kv => (_all.FirstOrDefault(i => i.ProductId == kv.Key)?.Price ?? 0) * kv.Value);

    public async Task LoadAsync()
    {
        if (Busy) return;
        Busy = true;
        try { Error = null; await LoadMenuAsync(); await LoadOrdersAsync(); }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        { Error = "The menu could not be read. Please ask at the counter."; }
        finally { Busy = false; }
    }

    private async Task LoadMenuAsync()
    {
        var reply = await portal.SendAsync("menu", null);
        if (!reply.Ok)
        {
            CanOrder = false;
            _all = new(); _categoryList = new();
            ApplyFilter(); RefreshCart();
            Message = reply.Status == 401
                ? "Sign in before your session to order from your seat, or order at the counter."
                : reply.Message ?? "The menu is not available right now.";
            return;
        }
        using var doc = JsonDocument.Parse(reply.BodyJson);
        var root = doc.RootElement;
        _currency = root.TryGetProperty("currency", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() ?? "INR" : "INR";
        CanOrder = root.GetProperty("canOrder").GetBoolean();
        Message = root.TryGetProperty("notice", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
        WalletText = $"Wallet {Money(root.GetProperty("walletBalance").GetDecimal())}";
        _categoryList = root.GetProperty("categories").EnumerateArray()
            .Select(x => (x.GetProperty("id").GetGuid(), x.GetProperty("name").GetString() ?? "Menu")).ToList();
        _all = root.GetProperty("items").EnumerateArray().Select(x =>
        {
            var price = x.GetProperty("price").GetDecimal();
            var card = new FoodItemCard
            {
                ProductId = x.GetProperty("productId").GetGuid(), CategoryId = x.GetProperty("categoryId").GetGuid(),
                Name = x.GetProperty("name").GetString() ?? "Item", Price = price, PriceText = Money(price),
                SoldOut = x.GetProperty("soldOut").GetBoolean(),
                ImageVersion = x.TryGetProperty("imageVersion", out var v) && v.ValueKind == JsonValueKind.String ? v.GetGuid() : null,
            };
            if (card.ImageVersion is Guid version && _pictures.TryGetValue((card.ProductId, version), out var cached)) card.Picture = cached;
            return card;
        }).ToList();
        if (_category is Guid selected && _categoryList.All(x => x.Id != selected)) _category = null;
        // Keep the cart honest: drop what left the menu or sold out.
        foreach (var id in _cart.Keys.Where(id => _all.All(i => i.ProductId != id || i.SoldOut)).ToList()) _cart.Remove(id);
        ApplyFilter();
        RefreshCart();
        foreach (var card in _all.Where(i => i.ImageVersion != null && !i.HasPicture).ToList())
            await LoadPictureAsync(card);
    }

    private async Task LoadPictureAsync(FoodItemCard card)
    {
        var reply = await portal.SendAsync("menu_image", new { productId = card.ProductId });
        if (!reply.Ok || reply.Read("dataUri") is not { } uri || !uri.StartsWith("data:image/jpeg;base64,", StringComparison.Ordinal)) return;
        card.Picture = uri;
        _pictures[(card.ProductId, card.ImageVersion!.Value)] = uri;
    }

    public void SelectCategory(Guid? categoryId) { _category = categoryId; ApplyFilter(); }

    private void ApplyFilter()
    {
        Categories.Clear();
        if (_categoryList.Count > 0)
        {
            Categories.Add(new FoodCategoryChip(null, "All", _category is null));
            foreach (var (id, name) in _categoryList) Categories.Add(new FoodCategoryChip(id, name, _category == id));
        }
        var query = Search.Trim();
        Items.Clear();
        foreach (var item in _all.Where(i => (_category is null || i.CategoryId == _category) &&
                     (query.Length == 0 || i.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase))))
            Items.Add(item);
    }

    public void Add(Guid productId)
    {
        var item = _all.FirstOrDefault(i => i.ProductId == productId);
        if (item is null || item.SoldOut) return;
        var quantity = _cart.GetValueOrDefault(productId);
        if (quantity >= MaxQuantity) { Error = $"At most {MaxQuantity} of each item."; return; }
        _cart[productId] = quantity + 1;
        Error = null;
        RefreshCart();
    }

    public void Remove(Guid productId)
    {
        if (!_cart.TryGetValue(productId, out var quantity)) return;
        if (quantity <= 1) _cart.Remove(productId); else _cart[productId] = quantity - 1;
        RefreshCart();
    }

    private void RefreshCart()
    {
        Cart.Clear();
        foreach (var (id, quantity) in _cart)
            if (_all.FirstOrDefault(i => i.ProductId == id) is { } item)
                Cart.Add(new FoodCartEntry(id, item.Name, quantity, Money(item.Price * quantity)));
        TotalText = Money(CartTotal);
        HasCart = Cart.Count > 0;
    }

    public async Task CheckoutAsync()
    {
        if (Busy || !HasCart) return;
        Busy = true;
        Error = null;
        try
        {
            var lines = _cart.OrderBy(kv => kv.Key).Select(kv => new { productId = kv.Key, quantity = kv.Value }).ToList();
            var total = CartTotal;
            var signature = JsonSerializer.Serialize(new { lines, total, note = Note.Trim() });
            if (_key is null || _keyCart != signature) { _key = Guid.NewGuid().ToString("N"); _keyCart = signature; }
            var reply = await portal.SendAsync("food_order", new { items = lines, expectedTotal = total, idempotencyKey = _key, note = Note.Trim() });
            if (!reply.Ok)
            {
                var refusal = reply.Message ?? "The order could not be placed.";
                if (reply.Status == 409) { _key = null; await LoadMenuAsync(); }
                Error = refusal; // otherwise the same key is kept: a retry can never order twice
                return;
            }
            _key = null; _cart.Clear(); Note = string.Empty;
            RefreshCart();
            await LoadMenuAsync();
            await LoadOrdersAsync();
            Message = "Order placed. We will bring it to your seat.";
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        { Error = "Something went wrong. If you are unsure whether the order was placed, check your orders below before trying again."; }
        finally { Busy = false; }
    }

    public async Task RefreshOrdersAsync()
    {
        if (Busy) return;
        try { await LoadOrdersAsync(); }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException) { }
    }

    private async Task LoadOrdersAsync()
    {
        var reply = await portal.SendAsync("food_orders", null);
        if (!reply.Ok) return;
        using var doc = JsonDocument.Parse(reply.BodyJson);
        var changes = new List<string>();
        var cards = new List<FoodOrderCard>();
        foreach (var o in doc.RootElement.EnumerateArray())
        {
            var id = o.GetProperty("id").GetGuid();
            var status = o.GetProperty("status").GetString() ?? "NEW";
            var number = o.GetProperty("orderNumber").GetString() ?? string.Empty;
            var shortNumber = number.Length > 6 ? number[^6..] : number;
            var summary = string.Join(", ", o.GetProperty("lines").EnumerateArray()
                .Select(l => $"{l.GetProperty("quantity").GetInt32()} × {l.GetProperty("name").GetString()}"));
            var reason = o.TryGetProperty("cancellationReason", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() : null;
            cards.Add(new FoodOrderCard(id, shortNumber, status, StatusText(status), summary, Money(o.GetProperty("total").GetDecimal())));
            if (_statuses.TryGetValue(id, out var previous) && previous != status)
                changes.Add(status switch
                {
                    "PREPARING" => $"Your order {shortNumber} is being prepared.",
                    "READY" => $"Your order {shortNumber} is ready.",
                    "DELIVERED" => $"Your order {shortNumber} was delivered. Enjoy!",
                    "CANCELLED" => $"Your order {shortNumber} was cancelled{(reason is null ? string.Empty : $" ({reason})")}. The money is back in your wallet.",
                    _ => $"Your order {shortNumber} changed.",
                });
            _statuses[id] = status;
        }
        Orders.Clear();
        foreach (var card in cards) Orders.Add(card);
        HasOrders = Orders.Count > 0;
        foreach (var change in changes) OrderStatusChanged?.Invoke(change);
    }

    /// <summary>The session ended: nothing of this player stays for the next one.</summary>
    public void Reset()
    {
        _cart.Clear(); _statuses.Clear(); _all = new(); _categoryList = new(); _category = null; _key = null;
        Note = string.Empty; Search = string.Empty; Message = null; Error = null; WalletText = string.Empty; CanOrder = false;
        Orders.Clear(); HasOrders = false;
        ApplyFilter(); RefreshCart();
    }

    private static string StatusText(string status) => status switch
    {
        "NEW" => "RECEIVED", "PREPARING" => "PREPARING", "READY" => "READY", "DELIVERED" => "DELIVERED", "CANCELLED" => "CANCELLED · REFUNDED",
        _ => status,
    };

    private string Money(decimal amount) =>
        _currency == "INR" ? "₹" + amount.ToString("0.00", CultureInfo.InvariantCulture) : $"{amount.ToString("0.00", CultureInfo.InvariantCulture)} {_currency}";
}
