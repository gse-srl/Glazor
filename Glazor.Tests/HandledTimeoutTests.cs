using Bunit;
using Glazor.EntityFrameworkCore;
using Glazor.Grds;
using Glazor.Grds.Filters;
using Glazor.Grds.Mdls;
using Glazor.Misc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using System.Collections.Concurrent;
using System.Data.Common;

namespace Glazor.Tests;

/// <summary>
/// A timeout the host handles, to show its own message say, leaves a Reload button in the grid's place, with nothing read: a
/// getter of a paged model would run the query again on the circuit, outside the spinner and with no token, and the host's
/// message would wait for it. The button reads again, under the spinner.
/// </summary>
public class HandledTimeoutTests
{
    public sealed class Row
    {
        public int Id { get; set; }
        public int? ParentId { get; set; }
        public string Name { get; set; } = "";
    }

    public sealed class RowsDb(DbContextOptions<RowsDb> options) : DbContext(options)
    {
        public DbSet<Row> Rows => Set<Row>();
    }

    private sealed class Factory(DbContextOptions<RowsDb> options) : IDbContextFactory<RowsDb>
    {
        public RowsDb CreateDbContext() => new(options);
    }

    // Delays every read while DelayMs is set, and records whether its token could stop it
    private sealed class SlowReads : DbCommandInterceptor
    {
        public volatile int DelayMs;
        public readonly ConcurrentQueue<bool> Cancellable = new();

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (DelayMs > 0)
            {
                Cancellable.Enqueue(cancellationToken.CanBeCanceled);
                await Task.Delay(DelayMs, cancellationToken);
            }
            return result;
        }

        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result)
        {
            if (DelayMs > 0)
            {
                Cancellable.Enqueue(false);
                Thread.Sleep(DelayMs);
            }
            return result;
        }
    }

    private SqliteConnection _connection = null!;
    private Factory _factory = null!;
    private SlowReads _slow = null!;

    [SetUp]
    public void Setup()
    {
        _connection = new SqliteConnection("Filename=:memory:");
        _connection.Open();
        _slow = new();
        _factory = new(new DbContextOptionsBuilder<RowsDb>().UseSqlite(_connection).AddInterceptors(_slow).Options);
        using RowsDb db = _factory.CreateDbContext();
        db.Database.EnsureCreated();
        for (int i = 1; i <= 30; i++)
            db.Rows.Add(new Row { Id = i, Name = $"n{i:D2}" });
        db.SaveChanges();
    }

    [TearDown]
    public void TearDown() => _connection.Dispose();

    /// <summary>
    /// On a paged EF model the render after a handled timeout reads nothing and draws the button alone, a later render raises no
    /// second timeout, and the button reads the rows again.
    /// </summary>
    [Test]
    public void AHandledTimeoutOnAPagedModelReadsNothingUntilTheUserActsTest()
    {
        using BunitContext ctx = TestSupport.NewContext();
        using EFDataGridModel<RowsDb, Row> model = new()
        {
            DbContextFactory = _factory,
            BaseQueryFn = (db, _) => db.Rows.AsNoTracking().OrderBy(r => r.Id),
            ItemKeyExpr = r => r.Id,
            MinRowsToRead = 10,
        };
        model.AddEFColumn("Name", new Column<Row, string>("Name"), r => r.Name);
        List<GridTimeoutException> seen = [];
        var cut = ctx.Render<Grigliaria<Row>>(ps => ps.Add(g => g.Model, model).Add(g => g.Spinner, new NoSpinner()).Add(g => g.PageSize, 5).Add(g => g.ReloadEnabled, true)
            .Add(g => g.OnTimeout, (GridTimeoutException e) => { seen.Add(e); return true; }));
        cut.Instance._spinnerHelper = new SpinnerHelper(10, 20, 1);
        Thread.Sleep(1_000);   // the first render's stabilizer reads the current item, at full speed
        Assert.That(cut.FindAll("th[aria-sort]"), Is.Not.Empty, "a sortable header to begin with");
        model.ForceReload(true);
        _slow.DelayMs = 1_000;
        cut.Render();
        cut.Render();   // as the host's message re-renders the page
        Assert.Multiple(() =>
        {
            Assert.That(seen, Has.Count.EqualTo(1), "one timeout, not one per render");
            Assert.That(_slow.Cancellable, Is.Not.Empty.And.All.True, "no read the spinner could not stop");
            Assert.That(cut.FindAll("table"), Is.Empty, "no grid drawn");
            Assert.That(cut.FindAll("button.wake"), Has.Count.EqualTo(1));
        });
        _slow.DelayMs = 0;
        cut.Find("button.wake").Click();
        Assert.That(cut.Markup, Does.Contain("n01"), "the button reads again");
        Assert.That(cut.FindAll("th[aria-sort]"), Is.Not.Empty, "the header sorts again");
    }

    /// <summary>On an EF tree the render after a handled timeout builds nothing, and the button builds the rows again.</summary>
    [Test]
    public void AHandledTimeoutOnATreeReadsNothingUntilTheUserActsTest()
    {
        using BunitContext ctx = TestSupport.NewContext();
        using EFFolderModel<RowsDb, Row> model = new()
        {
            DbContextFactory = _factory,
            RootsQueryFn = db => db.Rows.AsNoTracking().Where(r => r.ParentId == null).OrderBy(r => r.Id),
            ChildrenQueryFn = (db, parent) => db.Rows.AsNoTracking().Where(r => r.ParentId == parent.Id).OrderBy(r => r.Id),
            IsFolderFn = r => false,
            ItemKeyExpr = r => r.Id,
            MinRowsToRead = 10,
        };
        model.AddColumn("Name", new Column<Row, string>("Name"), r => r.Name);
        List<GridTimeoutException> seen = [];
        var cut = ctx.Render<Treegliaria<Row>>(ps => ps.Add(g => g.Model, model).Add(g => g.Spinner, new NoSpinner()).Add(g => g.PageSize, 5).Add(g => g.ReloadEnabled, true)
            .Add(g => g.RowHeight, 32).Add(g => g.OnTimeout, (GridTimeoutException e) => { seen.Add(e); return true; }));
        cut.FindComponent<Grigliaria<Row>>().Instance._spinnerHelper = new SpinnerHelper(10, 20, 1);
        Thread.Sleep(1_000);
        model.ForceReload(true);
        _slow.DelayMs = 1_000;
        cut.Render();
        cut.Render();
        Assert.Multiple(() =>
        {
            Assert.That(seen, Has.Count.EqualTo(1), "one timeout, not one per render");
            Assert.That(_slow.Cancellable, Is.Not.Empty.And.All.True, "no read the spinner could not stop");
        });
        _slow.DelayMs = 0;
        cut.Find("button.wake").Click();
        Assert.That(cut.Markup, Does.Contain("n01"), "the button reads again");
    }

    /// <summary>
    /// The button of a stopped EF tree reads its first page again under the spinner with the first row current, timing out
    /// again while the database is still slow.
    /// </summary>
    [Test]
    public async Task AnActionOnAStoppedTreeOnlyWakesItTest()
    {
        using BunitContext ctx = TestSupport.NewContext();
        using EFFolderModel<RowsDb, Row> model = new()
        {
            DbContextFactory = _factory,
            RootsQueryFn = db => db.Rows.AsNoTracking().Where(r => r.ParentId == null).OrderBy(r => r.Id),
            ChildrenQueryFn = (db, parent) => db.Rows.AsNoTracking().Where(r => r.ParentId == parent.Id).OrderBy(r => r.Id),
            IsFolderFn = r => false,
            ItemKeyExpr = r => r.Id,
            MinRowsToRead = 10,
        };
        model.AddColumn("Name", new Column<Row, string>("Name"), r => r.Name);
        List<GridTimeoutException> seen = [];
        var cut = ctx.Render<Treegliaria<Row>>(ps => ps.Add(g => g.Model, model).Add(g => g.Spinner, new NoSpinner()).Add(g => g.PageSize, 5)
            .Add(g => g.RowHeight, 32).Add(g => g.OnTimeout, (GridTimeoutException e) => { seen.Add(e); return true; }));
        await cut.InvokeAsync(() => model.SetCurrentRow(12));   // a reload keeps the way back to it
        cut.Render();
        cut.FindComponent<Grigliaria<Row>>().Instance._spinnerHelper = new SpinnerHelper(10, 20, 1);
        Thread.Sleep(1_000);
        model.ForceReload(true);
        _slow.DelayMs = 1_000;
        cut.Render();
        await cut.Find("button.wake").ClickAsync(new());
        Assert.Multiple(() =>
        {
            Assert.That(seen, Has.Count.EqualTo(2), "the wake reads again, under the spinner");
            Assert.That(_slow.Cancellable, Is.Not.Empty.And.All.True, "no read the spinner could not stop");
        });
        _slow.DelayMs = 0;
        await cut.Find("button.wake").ClickAsync(new());
        Assert.Multiple(() =>
        {
            Assert.That(cut.Markup, Does.Contain("n01"), "woken on the first page");
            Assert.That(model.GetCurrentRow(), Is.EqualTo(0), "with the first row current");
        });
    }

    private EFDataGridModel<RowsDb, Row> FlatModel()
    {
        EFDataGridModel<RowsDb, Row> model = new()
        {
            DbContextFactory = _factory,
            BaseQueryFn = (db, _) => db.Rows.AsNoTracking().OrderBy(r => r.Id),
            ItemKeyExpr = r => r.Id,
            MinRowsToRead = 10,
        };
        model.AddEFColumn("Name", new Column<Row, string>("Name"), r => r.Name);
        return model;
    }

    private EFFolderModel<RowsDb, Row> TreeModel()
    {
        EFFolderModel<RowsDb, Row> model = new()
        {
            DbContextFactory = _factory,
            RootsQueryFn = db => db.Rows.AsNoTracking().Where(r => r.ParentId == null).OrderBy(r => r.Id),
            ChildrenQueryFn = (db, parent) => db.Rows.AsNoTracking().Where(r => r.ParentId == parent.Id).OrderBy(r => r.Id),
            IsFolderFn = r => false,
            ItemKeyExpr = r => r.Id,
            MinRowsToRead = 10,
        };
        model.AddColumn("Name", new Column<Row, string>("Name"), r => r.Name);
        return model;
    }

    private static Task PressCtrlSpaceAsync(IRenderedComponent<Microsoft.AspNetCore.Components.IComponent> cut) =>
        cut.InvokeAsync(() => cut.FindComponents<KeyAction>().Single(k => k.Instance.CtrlKey && !k.Instance.ShiftKey && k.Instance.Key == " ")
            .Instance.OnKey.InvokeAsync(new KeyAction.KeyEvent(null, null, null)));

    /// <summary>
    /// A page that grows during an edit, as a VertResizer gives it on a resize, can time out and stop the grid with the edit
    /// pending: waking it keeps the current row, which the edit holds, rather than moving it to the first row.
    /// </summary>
    [Test]
    public async Task AWakeDuringAnEditKeepsTheCurrentRowTest()
    {
        using BunitContext ctx = TestSupport.NewContext();
        using EditableEFDataGridModel<RowsDb, Row> model = new()
        {
            DbContextFactory = _factory,
            BaseQueryFn = (db, _) => db.Rows.AsNoTracking().OrderBy(r => r.Id),
            ItemKeyExpr = r => r.Id,
            MinRowsToRead = 10,
        };
        model.AddEFColumn("Name", new Column<Row, string>("Name"), r => r.Name);
        var cut = ctx.Render<Grigliaria<Row>>(ps => ps.Add(g => g.Model, model).Add(g => g.Spinner, new NoSpinner()).Add(g => g.PageSize, 5)
            .Add(g => g.OnTimeout, (GridTimeoutException e) => true));
        cut.Instance._spinnerHelper = new SpinnerHelper(10, 20, 1);
        Thread.Sleep(1_000);
        await cut.InvokeAsync(() => model.SetCurrentRow(3));
        await cut.InvokeAsync(async () => await model.EditAsync());
        _slow.DelayMs = 1_000;
        cut.Render(ps => ps.Add(g => g.PageSize, 20));
        Assert.That(cut.Instance.Stopped, Is.True, "stopped with the edit pending");
        _slow.DelayMs = 0;
        await cut.Find("button.wake").ClickAsync(new());
        Assert.Multiple(() =>
        {
            Assert.That(cut.Instance.Stopped, Is.False);
            Assert.That(model.GetCurrentRow(), Is.EqualTo(3), "the row the edit holds");
            Assert.That(model.IsEditPending(), Is.True);
        });
    }

    /// <summary>The tree grid's own keys, Ctrl+Space here, only wake a stopped tree: run, they would rebuild it outside the spinner.</summary>
    [Test]
    public async Task ATreeKeyOnAStoppedTreeOnlyWakesItTest()
    {
        using BunitContext ctx = TestSupport.NewContext();
        using var model = TreeModel();
        var cut = ctx.Render<Treegliaria<Row>>(ps => ps.Add(g => g.Model, model).Add(g => g.Spinner, new NoSpinner()).Add(g => g.PageSize, 5)
            .Add(g => g.RowHeight, 32).Add(g => g.OnTimeout, (GridTimeoutException e) => true));
        var inner = cut.FindComponent<Grigliaria<Row>>().Instance;
        inner._spinnerHelper = new SpinnerHelper(10, 20, 1);
        Thread.Sleep(1_000);
        model.ForceReload(true);
        _slow.DelayMs = 1_000;
        cut.Render();
        Assert.That(inner.Stopped, Is.True, "stopped");
        _slow.DelayMs = 0;
        _slow.Cancellable.Clear();
        await PressCtrlSpaceAsync(cut);
        Assert.Multiple(() =>
        {
            Assert.That(_slow.Cancellable, Is.All.True, "no read outside the spinner");
            Assert.That(inner.Stopped, Is.False, "woken");
        });
    }

    /// <summary>
    /// MultiSelGrid's own Ctrl+Space only wakes a grid stopped while paging past the rows read: run, it would read the row
    /// outside the spinner and change the selection.
    /// </summary>
    [Test]
    public async Task AMultiSelKeyOnAStoppedGridOnlyWakesItTest()
    {
        using BunitContext ctx = TestSupport.NewContext();
        using var model = FlatModel();
        SetSelectionModel<Row> selection = new(new HashSet<Row>(), defensiveCopy: false);
        var cut = ctx.Render<MultiSelGrid<Row>>(ps => ps.Add(g => g.Model, model).Add(g => g.SelectionModel, selection)
            .Add(g => g.Spinner, new NoSpinner()).Add(g => g.PageSize, 5).Add(g => g.OnTimeout, (GridTimeoutException e) => true));
        var inner = cut.FindComponent<Grigliaria<Row>>().Instance;
        inner._spinnerHelper = new SpinnerHelper(10, 20, 1);
        Thread.Sleep(1_000);
        _slow.DelayMs = 1_000;
        await cut.InvokeAsync(() => model.SetCurrentRow(25));   // as PageDown past the rows read
        cut.Render();
        Assert.That(inner.Stopped, Is.True, "stopped");
        _slow.DelayMs = 0;
        _slow.Cancellable.Clear();
        await PressCtrlSpaceAsync(cut);
        Assert.Multiple(() =>
        {
            Assert.That(_slow.Cancellable, Is.All.True, "no read outside the spinner");
            Assert.That(inner.Stopped, Is.False, "woken");
            Assert.That(selection.SelectedCount(), Is.EqualTo(0), "the key dropped");
        });
    }

    /// <summary>
    /// The filter dialog asked for on a stopped grid, by the host or the layout dialog's link, wakes the grid instead of opening:
    /// its OK would be dropped, and the host's callback told of a filter not applied.
    /// </summary>
    [Test]
    public async Task TheFilterDialogOnAStoppedGridWakesItInsteadTest()
    {
        using BunitContext ctx = TestSupport.NewContext();
        using var model = FlatModel();
        var cut = ctx.Render<Grigliaria<Row>>(ps => ps.Add(g => g.Model, model).Add(g => g.Spinner, new NoSpinner()).Add(g => g.PageSize, 5)
            .Add(g => g.OnTimeout, (GridTimeoutException e) => true));
        cut.Instance._spinnerHelper = new SpinnerHelper(10, 20, 1);
        Thread.Sleep(1_000);
        model.ForceReload(true);
        _slow.DelayMs = 1_000;
        cut.Render();
        Assert.That(cut.Instance.Stopped, Is.True, "stopped");
        _slow.DelayMs = 0;
        await cut.InvokeAsync(() => cut.Instance.ShowFilterDialogAsync("Name", null));
        Assert.Multiple(() =>
        {
            Assert.That(cut.Instance.Stopped, Is.False, "woken");
            Assert.That(cut.FindComponent<FilterDefDlg>().FindAll("input[id$=_value]"), Is.Empty, "the dialog not opened");
        });
    }

    /// <summary>A model swapped in on a stopped grid shows: it is not the one whose read timed out.</summary>
    [Test]
    public void ANewModelEndsTheStopTest()
    {
        using BunitContext ctx = TestSupport.NewContext();
        using var model = FlatModel();
        var cut = ctx.Render<Grigliaria<Row>>(ps => ps.Add(g => g.Model, model).Add(g => g.Spinner, new NoSpinner()).Add(g => g.PageSize, 5)
            .Add(g => g.OnTimeout, (GridTimeoutException e) => true));
        cut.Instance._spinnerHelper = new SpinnerHelper(10, 20, 1);
        Thread.Sleep(1_000);
        model.ForceReload(true);
        _slow.DelayMs = 1_000;
        cut.Render();
        Assert.That(cut.Instance.Stopped, Is.True, "stopped");
        DataGridModel<Row> other = new([new Row { Id = 1, Name = "other1" }]);
        other.AddColumn("Name", new Column<Row, string>("Name"), r => r.Name);
        cut.Render(ps => ps.Add(g => g.Model, other));
        Assert.That(cut.Markup, Does.Contain("other1"));
    }

    private IRenderedComponent<Grigliaria<Row>> RenderStoppable(BunitContext ctx, IDataGridModel<Row> model,
        Action<ComponentParameterCollectionBuilder<Grigliaria<Row>>>? more = null)
    {
        var cut = ctx.Render<Grigliaria<Row>>(ps =>
        {
            ps.Add(g => g.Model, model).Add(g => g.Spinner, new NoSpinner()).Add(g => g.PageSize, 5)
                .Add(g => g.OnTimeout, (GridTimeoutException e) => true);
            more?.Invoke(ps);
        });
        cut.Instance._spinnerHelper = new SpinnerHelper(10, 20, 1);
        Thread.Sleep(1_000);
        return cut;
    }

    /// <summary>A filter the host sets on a stopped grid is read once the user acts: the stopped render reads nothing for the type-ahead.</summary>
    [Test]
    public async Task AFilterSetOnAStoppedGridReadsNothingTest()
    {
        using BunitContext ctx = TestSupport.NewContext();
        using var model = FlatModel();
        var cut = RenderStoppable(ctx, model);
        model.ForceReload(true);
        _slow.DelayMs = 1_000;
        cut.Render();
        Assert.That(cut.Instance.Stopped, Is.True, "stopped");
        _slow.DelayMs = 300;
        _slow.Cancellable.Clear();
        await cut.InvokeAsync(() => cut.Instance.SetFilter("Name", new DefaultDef { Value = "n0" }));
        Assert.Multiple(() =>
        {
            Assert.That(_slow.Cancellable, Is.All.True, "no read outside the spinner");
            Assert.That(cut.Instance.Stopped, Is.True, "still stopped");
        });
    }

    /// <summary>The row dialog asked for on a stopped tree wakes it instead: opening would rebuild the tree outside the spinner.</summary>
    [Test]
    public async Task TheRowDialogOnAStoppedTreeWakesItInsteadTest()
    {
        using BunitContext ctx = TestSupport.NewContext();
        using var model = TreeModel();
        var cut = ctx.Render<Treegliaria<Row>>(ps => ps.Add(g => g.Model, model).Add(g => g.Spinner, new NoSpinner()).Add(g => g.PageSize, 5)
            .Add(g => g.RowHeight, 32).Add(g => g.RowDialogEnabled, true).Add(g => g.OnTimeout, (GridTimeoutException e) => true));
        var inner = cut.FindComponent<Grigliaria<Row>>().Instance;
        inner._spinnerHelper = new SpinnerHelper(10, 20, 1);
        Thread.Sleep(1_000);
        model.ForceReload(true);
        _slow.DelayMs = 1_000;
        cut.Render();
        Assert.That(inner.Stopped, Is.True, "stopped");
        _slow.DelayMs = 0;
        _slow.Cancellable.Clear();
        await cut.InvokeAsync(() => cut.Instance.ShowRowDialogAsync());
        Assert.Multiple(() =>
        {
            Assert.That(_slow.Cancellable, Is.All.True, "no read outside the spinner");
            Assert.That(inner.Stopped, Is.False, "woken");
        });
    }

    /// <summary>A grid that stops under its row dialog closes it: the dialog's Next would read the model outside the spinner.</summary>
    [Test]
    public async Task AStoppedGridClosesItsRowDialogTest()
    {
        using BunitContext ctx = TestSupport.NewContext();
        using var model = FlatModel();
        var cut = RenderStoppable(ctx, model, ps => ps.Add(g => g.RowDialogEnabled, true));
        await cut.InvokeAsync(() => model.SetCurrentRow(3));
        await cut.InvokeAsync(() => cut.Instance.ShowRowDialogAsync());
        model.ForceReload(true);
        _slow.DelayMs = 1_000;
        cut.Render();
        Assert.Multiple(() =>
        {
            Assert.That(cut.Instance.Stopped, Is.True, "stopped");
            Assert.That(cut.FindComponents<RowViewDlg<Row>>(), Is.Empty, "the dialog gone");
        });
    }

    /// <summary>A handled timeout reading up to the last row, on End, stops the grid as one in the render's fetch does.</summary>
    [Test]
    public async Task AHandledTimeoutOnEndStopsTheGridTest()
    {
        using BunitContext ctx = TestSupport.NewContext();
        using var model = FlatModel();
        var cut = RenderStoppable(ctx, model, ps => ps.Add(g => g.GotoLastKnown, false));
        _slow.DelayMs = 1_000;
        await cut.InvokeAsync(() => cut.FindComponents<KeyAction>().Single(k => k.Instance.Key == "End")
            .Instance.OnKey.InvokeAsync(new KeyAction.KeyEvent(null, null, null)));
        Assert.That(cut.Instance.Stopped, Is.True);
    }

    /// <summary>The Reload button gives the focus back to the grid, whose keys work at once: the button itself goes.</summary>
    [Test]
    public async Task TheReloadButtonLeavesTheFocusOnTheGridTest()
    {
        using BunitContext ctx = TestSupport.NewContext();
        using var model = FlatModel();
        var cut = RenderStoppable(ctx, model);
        model.ForceReload(true);
        _slow.DelayMs = 1_000;
        cut.Render();
        Assert.That(cut.Instance.Stopped, Is.True, "stopped");
        _slow.DelayMs = 0;
        var mainDiv = (Microsoft.AspNetCore.Components.ElementReference)typeof(Grigliaria<Row>)
            .GetField("mainDivRef", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(cut.Instance)!;
        await cut.Find("button.wake").ClickAsync(new());
        Assert.That(ctx.JSInterop.Invocations["Blazor._internal.domWrapper.focus"]
            .Any(i => i.Arguments[0] is Microsoft.AspNetCore.Components.ElementReference e && e.Id == mainDiv.Id), Is.True);
    }

    // A host page with a button of its own over the grid: its click runs as an event handler, the grid rendering after it
    private sealed class Host : Microsoft.AspNetCore.Components.ComponentBase
    {
        [Microsoft.AspNetCore.Components.Parameter] public IDataGridModel<Row> Model { get; set; } = null!;
        [Microsoft.AspNetCore.Components.Parameter] public Func<Grigliaria<Row>, Task> OnClick { get; set; } = null!;
        public Grigliaria<Row> Grid = null!;

        protected override void BuildRenderTree(Microsoft.AspNetCore.Components.Rendering.RenderTreeBuilder b)
        {
            b.OpenElement(0, "button");
            b.AddAttribute(1, "class", "host");
            b.AddAttribute(2, "onclick", Microsoft.AspNetCore.Components.EventCallback.Factory.Create<Microsoft.AspNetCore.Components.Web.MouseEventArgs>(this, () => OnClick(Grid)));
            b.CloseElement();
            b.OpenComponent<Grigliaria<Row>>(3);
            b.AddAttribute(4, nameof(Grigliaria<Row>.Model), Model);
            b.AddAttribute(5, nameof(Grigliaria<Row>.Spinner), new NoSpinner());
            b.AddAttribute(6, nameof(Grigliaria<Row>.PageSize), 5);
            b.AddAttribute(7, nameof(Grigliaria<Row>.OnTimeout), (Func<GridTimeoutException, bool>)(e => true));
            b.AddAttribute(8, nameof(Grigliaria<Row>.RowDialogEnabled), true);
            b.AddAttribute(9, nameof(Grigliaria<Row>.Layoutable), true);
            b.AddComponentReferenceCapture(10, r => Grid = (Grigliaria<Row>)r);
            b.CloseComponent();
        }
    }

    /// <summary>
    /// A host handler asking a stopped grid for a dialog twice in one turn: the first call wakes it, and the second, before the
    /// render that draws the dialogs again, does nothing either, rather than reach a dialog disposed while stopped.
    /// </summary>
    [TestCase("filter")]
    [TestCase("layout")]
    [TestCase("row")]
    public void ADialogAskedTwiceOfAStoppedGridInOneTurnTest(string dialog)
    {
        using BunitContext ctx = TestSupport.NewContext();
        using var model = FlatModel();
        Func<Grigliaria<Row>, Task> show = dialog switch
        {
            "filter" => grid => grid.ShowFilterDialogAsync("Name", null),
            "layout" => grid => grid.ShowLayoutDialogAsync(),
            _ => grid => grid.ShowRowDialogAsync(),
        };
        var cut = ctx.Render<Host>(ps => ps.Add(h => h.Model, model).Add(h => h.OnClick, async grid =>
        {
            await show(grid);   // wakes it
            await show(grid);   // the grid has not rendered yet
        }));
        cut.Instance.Grid._spinnerHelper = new SpinnerHelper(10, 20, 1);
        Thread.Sleep(1_000);
        model.ForceReload(true);
        _slow.DelayMs = 1_000;
        cut.FindComponent<Grigliaria<Row>>().Render();
        Assert.That(cut.Instance.Grid.Stopped, Is.True, "stopped");
        _slow.DelayMs = 0;
        Assert.DoesNotThrow(() => cut.Find("button.host").Click());
        Assert.That(cut.Instance.Grid.Stopped, Is.False, "woken");
    }
}
