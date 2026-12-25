using Glazor.Grds;
using Glazor.Grds.Filters;
using Glazor.Grds.Mdls;
using Glazor.Demo.Data;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.Data.Sqlite;

namespace Glazor.Demo.Components.Pages;

public partial class Sales : IDisposable
{
    [Inject] private SalesSource Source { get; init; } = null!;

    [CascadingParameter] public GuiHelper Gui { get; set; } = null!;

    private EditablePagedDataGridModel<SaleRow> _model = null!;
    private IReadOnlyList<string> _countries = [];

    private readonly DayDef _dateFDef = new();
    private ListDistinctDef<string, string> _countryFDef = null!;

    // The dates have no time: the filter asks for a day, and "To" covers all of it
    private sealed class DayDef : DateDef<DateTime>
    {
        protected override InputDateType GetInputDateType() => InputDateType.Date;

        public override DayDef Clone() => new() { IncludeNull = IncludeNull, From = From, To = To };
    }

    protected override async Task OnInitializedAsync()
    {
        _model = new()
        {
            ItemKeyExpr = s => s.Id,
            ReadPageFn = Source.ReadPageAsync,
            ReadRowFn = Source.ReadRowAsync,
            MinRowsToRead = 200,
        };
        _countryFDef = new(startFull: true) { ItemsFn = () => _countries, ValueFn = c => c };
        _countries = await Source.CountriesAsync();
    }

    private async Task SaveAsync(GridPost<SaleRow> post)
    {
        try
        {
            if (!await Source.SaveAsync(post.Item))
                await Gui.Error(new InvalidOperationException($"Sale {post.Item.Id} not found"), "The sale is no longer there.");
            await _model.PostAsync();   // reads the row back, or drops it when it is gone
        }
        catch (SqliteException e)
        {
            await Gui.Error(e, "The database refused the change, which was not saved.");   // the row stays in edit
        }
    }

    private Task RemoveAsync(SaleRow row) => Gui.OpenConfirm("Remove sale", $"Remove the sale of \"{row.Track}\" to {row.Customer}?", async () =>
    {
        await Source.RemoveAsync(row);
        await _model.ReloadItemAsync(_model.GetCurrentRow());   // finds the row gone and drops it
        StateHasChanged();   // the OK is the layout's event, which does not render this page and its grid
    });

    public void Dispose() => _model.Dispose();
}
