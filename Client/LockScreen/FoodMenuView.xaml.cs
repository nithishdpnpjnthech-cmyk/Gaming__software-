using System;
using System.Windows;
using System.Windows.Controls;
using GamingCafe.LockScreen.ViewModels;

namespace GamingCafe.LockScreen;

/// <summary>The food menu, cart and order list of the Player Hub (state and rules live in <see cref="CustomerFoodViewModel"/>).</summary>
public partial class FoodMenuView : UserControl
{
    public FoodMenuView() => InitializeComponent();

    private CustomerFoodViewModel? Model => DataContext as CustomerFoodViewModel;

    private void Category_Click(object sender, RoutedEventArgs e) => Model?.SelectCategory((sender as FrameworkElement)?.Tag as Guid?);

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: Guid id }) Model?.Add(id);
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: Guid id }) Model?.Remove(id);
    }

    private async void Checkout_Click(object sender, RoutedEventArgs e)
    {
        if (Model is { } model) await model.CheckoutAsync();
    }
}
