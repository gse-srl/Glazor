namespace Glazor.Grds.Mdls;

// A model shown without filters: the lists inside the filter dialogs, whose columns, a host's included, get no filter of their own
internal sealed class NotFilterableModel<TGridItem>(IDataGridModel<TGridItem> wrapped) : DataGridModelWrapper<TGridItem>(wrapped)
{
    public override bool IsFilterable() => false;

    // Its values are being read: until then the grid says so, not that there are none
    internal bool Loading { get; set; }
}
