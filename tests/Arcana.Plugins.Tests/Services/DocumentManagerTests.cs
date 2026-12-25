using Arcana.Plugins.Contracts;
using Arcana.Plugins.Services.Impl;
using FluentAssertions;
using Xunit;

namespace Arcana.Plugins.Tests.Services;

public class DocumentManagerTests
{
    private readonly DocumentManagerImpl _manager = new();
    private readonly DocumentInfo _order = new() { Id = "order-1", Title = "Order 1", PageType = typeof(string) };

    [Fact]
    public void RegisterDocument_ShouldTrackItUnderItsModule()
    {
        DocumentManagerEventArgs? opened = null;
        _manager.DocumentOpened += (_, e) => opened = e;

        _manager.RegisterDocument("OrderModule", _order);

        opened!.ModuleId.Should().Be("OrderModule");
        opened.Document.Should().BeSameAs(_order);
        _manager.IsDocumentOpen("order-1").Should().BeTrue();
        _manager.GetDocumentModule("order-1").Should().Be("OrderModule");
        _manager.GetDocuments("OrderModule").Should().Equal(_order);
        _manager.GetAllDocuments().Should().Equal(("OrderModule", _order));
        _manager.GetDocuments("CustomerModule").Should().BeEmpty();
    }

    [Fact]
    public void UnregisterDocument_ShouldForgetItAndRaiseClosedOnce()
    {
        var closed = new List<string>();
        _manager.DocumentClosed += (_, e) => closed.Add(e.Document.Id);
        _manager.RegisterDocument("OrderModule", _order);

        _manager.UnregisterDocument("OrderModule", "order-1");
        _manager.UnregisterDocument("OrderModule", "order-1");
        _manager.UnregisterDocument("CustomerModule", "order-1");

        closed.Should().Equal("order-1");
        _manager.IsDocumentOpen("order-1").Should().BeFalse();
        _manager.GetDocumentModule("order-1").Should().BeNull();
    }

    [Fact]
    public void PoppedOutDocument_ShouldStayOpenUntilItsWindowCloses()
    {
        var events = new List<string>();
        _manager.FloatingWindowCreated += (_, e) => events.Add("created " + e.Window.Id);
        _manager.FloatingWindowClosed += (_, e) => events.Add("closed " + e.Window.Id);
        var window = new FloatingWindowInfo { Id = "w1", ModuleId = "OrderModule", Document = _order };

        _manager.RegisterFloatingWindow(window);
        _manager.GetFloatingWindows().Should().Equal(window);
        _manager.IsDocumentOpen("order-1").Should().BeTrue();

        _manager.UnregisterFloatingWindow("w1");
        _manager.UnregisterFloatingWindow("w1");
        _manager.IsDocumentOpen("order-1").Should().BeFalse();
        events.Should().Equal("created w1", "closed w1");
    }
}
