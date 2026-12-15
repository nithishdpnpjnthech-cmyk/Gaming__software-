using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using GamingCafe.LockScreen.ViewModels;
using Xunit;

namespace GamingCafe.Agent.Tests;

public sealed class CustomerFoodViewModelTests
{
    private static readonly Guid Burger = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Cola = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Snacks = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid Drinks = Guid.Parse("44444444-4444-4444-4444-444444444444");

    private sealed class Portal : ICustomerPortal
    {
        public readonly List<(string Operation, string Body)> Calls = new();
        public decimal BurgerPrice = 80;
        public string OrderStatus = "NEW";
        public CustomerPortalReply? OrderReply;

        public Task<CustomerPortalReply> SendAsync(string operation, object? body)
        {
            Calls.Add((operation, JsonSerializer.Serialize(body)));
            var reply = operation switch
            {
                "menu" => new CustomerPortalReply(200, JsonSerializer.Serialize(new
                {
                    categories = new[] { new { id = Snacks, name = "Snacks" }, new { id = Drinks, name = "Drinks" } },
                    items = new object[]
                    {
                        new { productId = Burger, categoryId = Snacks, name = "Burger", price = BurgerPrice, soldOut = false, imageVersion = (Guid?)Guid.Parse("55555555-5555-5555-5555-555555555555") },
                        new { productId = Cola, categoryId = Drinks, name = "Cola", price = 30m, soldOut = false, imageVersion = (Guid?)null },
                    },
                    walletBalance = 250m, currency = "INR", canOrder = true, notice = (string?)null,
                })),
                "menu_image" => new(200, "{\"dataUri\":\"data:image/jpeg;base64,/9j/2wBD\"}"),
                "food_order" => OrderReply ?? new(200, "{}"),
                "food_orders" => new(200, JsonSerializer.Serialize(new[]
                {
                    new { id = Guid.Parse("66666666-6666-6666-6666-666666666666"), orderNumber = "FOOD-20261214-ABC123", status = OrderStatus, total = 110m,
                          lines = new[] { new { name = "Burger", quantity = 1 }, new { name = "Cola", quantity = 1 } }, cancellationReason = (string?)null },
                })),
                _ => new(404, "{}"),
            };
            return Task.FromResult(reply);
        }

        public IReadOnlyList<JsonElement> Orders() =>
            Calls.Where(c => c.Operation == "food_order").Select(c => JsonDocument.Parse(c.Body).RootElement).ToList();
    }

    [Fact]
    public async Task The_menu_filters_by_category_and_search_and_fetches_each_photo_once()
    {
        var portal = new Portal();
        var vm = new CustomerFoodViewModel(portal);
        await vm.LoadAsync();
        vm.Items.Should().HaveCount(2);
        vm.Items.Single(i => i.ProductId == Burger).HasPicture.Should().BeTrue();
        vm.Items.Single(i => i.ProductId == Cola).Initials.Should().Be("CO");
        vm.Categories.Select(c => c.Name).Should().Equal("All", "Snacks", "Drinks");
        vm.SelectCategory(Drinks);
        vm.Items.Should().ContainSingle(i => i.ProductId == Cola);
        vm.SelectCategory(null);
        vm.Search = "burg";
        vm.Items.Should().ContainSingle(i => i.ProductId == Burger);
        vm.Search = "";
        await vm.LoadAsync(); // the 15-second price refresh
        portal.Calls.Count(c => c.Operation == "menu_image").Should().Be(1, "an unchanged photo is not fetched again");
        vm.Items.Single(i => i.ProductId == Burger).HasPicture.Should().BeTrue();
    }

    [Fact]
    public async Task The_cart_totals_orders_with_the_expected_total_and_empties_after_success()
    {
        var portal = new Portal();
        var vm = new CustomerFoodViewModel(portal);
        await vm.LoadAsync();
        vm.Add(Burger); vm.Add(Cola); vm.Add(Cola); vm.Remove(Cola);
        vm.TotalText.Should().Be("₹110.00");
        vm.Note = "no onions";
        await vm.CheckoutAsync();
        var order = portal.Orders().Should().ContainSingle().Subject;
        order.GetProperty("expectedTotal").GetDecimal().Should().Be(110m);
        order.GetProperty("items").GetArrayLength().Should().Be(2);
        order.GetProperty("note").GetString().Should().Be("no onions");
        vm.HasCart.Should().BeFalse();
        vm.Message.Should().Contain("Order placed");
        vm.Orders.Should().ContainSingle(o => o.Number == "ABC123" && o.StatusText == "RECEIVED");
    }

    [Fact]
    public async Task A_retry_reuses_the_key_and_a_price_change_reloads_the_menu_with_a_new_key()
    {
        var portal = new Portal { OrderReply = new(503, "{\"message\":\"The server could not be reached.\"}") };
        var vm = new CustomerFoodViewModel(portal);
        await vm.LoadAsync();
        vm.Add(Burger);
        await vm.CheckoutAsync();
        await vm.CheckoutAsync();
        vm.HasCart.Should().BeTrue("nothing is lost when the server cannot be reached");

        portal.BurgerPrice = 90;
        portal.OrderReply = new(409, "{\"code\":\"price_changed\",\"message\":\"Prices have changed. Please review your cart before ordering.\"}");
        await vm.CheckoutAsync();
        vm.Error.Should().Contain("Prices have changed");
        vm.TotalText.Should().Be("₹90.00", "the cart shows the new price before the player confirms again");
        portal.OrderReply = new(200, "{}");
        await vm.CheckoutAsync();

        var keys = portal.Orders().Select(o => o.GetProperty("idempotencyKey").GetString()).ToList();
        keys.Should().HaveCount(4);
        keys[0].Should().Be(keys[1]).And.Be(keys[2], "the same cart is the same request until the server refuses it");
        keys[3].Should().NotBe(keys[0]);
        portal.Orders()[3].GetProperty("expectedTotal").GetDecimal().Should().Be(90m);
    }

    [Fact]
    public async Task Kitchen_progress_is_announced_once_per_change_and_reset_clears_the_player()
    {
        var portal = new Portal();
        var vm = new CustomerFoodViewModel(portal);
        var news = new List<string>();
        vm.OrderStatusChanged += news.Add;
        await vm.LoadAsync();
        vm.HasOpenOrders.Should().BeTrue();
        portal.OrderStatus = "READY";
        await vm.RefreshOrdersAsync();
        await vm.RefreshOrdersAsync();
        news.Should().ContainSingle().Which.Should().Contain("ABC123").And.Contain("ready");
        portal.OrderStatus = "DELIVERED";
        await vm.RefreshOrdersAsync();
        vm.HasOpenOrders.Should().BeFalse();
        vm.Add(Burger);
        vm.Reset();
        vm.Orders.Should().BeEmpty();
        vm.Cart.Should().BeEmpty();
        vm.Items.Should().BeEmpty();
    }

    [Fact]
    public async Task Without_a_signed_in_player_the_counter_is_suggested()
    {
        var vm = new CustomerFoodViewModel(new SignedOut());
        await vm.LoadAsync();
        vm.Items.Should().BeEmpty();
        vm.CanOrder.Should().BeFalse();
        vm.Message.Should().Contain("counter");
    }

    private sealed class SignedOut : ICustomerPortal
    {
        public Task<CustomerPortalReply> SendAsync(string operation, object? body) =>
            Task.FromResult(new CustomerPortalReply(401, "{\"code\":\"signed_out\"}"));
    }
}
