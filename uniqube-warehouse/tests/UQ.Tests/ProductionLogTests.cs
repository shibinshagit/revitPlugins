using UQ.Core.Export;
using Xunit;

namespace UQ.Tests;

public class ProductionLogTests
{
    static readonly ProductionLog.Element[] Model =
    [
        new("F02-C1-1", "INT-C1", ["L", "R"]),
        new("F02-C1-2", "INT-C1", ["L", "R"]),
        new("F03-C1-1", "INT-C1", ["L", "R"]),
    ];

    [Fact]
    public void Parses_header_in_any_order_and_quoted_fields()
    {
        var (r, skipped) = ProductionLog.Parse(
            "\uFEFFstatus,mark,hand,qty,coil,job,batch,time,operator\r\nOK,INT-C1,L,2,\"C-881, heat 4\",QW12,B01,2026-12-18T09:00,ali\r\n");
        Assert.Empty(skipped);
        var x = Assert.Single(r);
        Assert.Equal(("INT-C1", "L", 2, "C-881, heat 4", "QW12"), (x.Mark, x.Hand, x.Qty, x.Coil, x.Job));
    }

    [Fact]
    public void Hand_may_be_part_of_the_mark_and_header_is_optional()
    {
        var (r, _) = ProductionLog.Parse("QW12,B01,INT-C1R,,1,C-9,09:00,ali,OK");
        Assert.Equal(("INT-C1", "R"), (r[0].Mark, r[0].Hand));
    }

    [Fact]
    public void Element_is_made_only_when_both_channels_are_made()
    {
        var (r, _) = ProductionLog.Parse("""
            job,batch,mark,hand,qty,coil,time,operator,status
            QW12,B01,INT-C1,L,3,C-1,09:00,ali,OK
            QW12,B01,INT-C1,R,2,C-2,09:10,ali,OK
            QW12,B01,INT-C1,R,1,C-2,09:20,ali,SCRAP
            QW12,B01,INT-R1,L,1,C-3,09:30,ali,OK
            QW99,B01,INT-C1,R,5,C-4,09:40,ali,OK
            """);
        var a = ProductionLog.Allocate(Model, r, "QW12");
        Assert.Equal(["MADE", "MADE", "PART MADE"], a.Elements.Select(e => e.Status));
        Assert.Equal("C-1 C-2", a.Elements[0].Coil);
        Assert.Equal(1, a.Scrapped);
        Assert.Equal(["INT-R1L x1"], a.NotInModel);
        Assert.Contains(a.Skipped, s => s.Contains("other jobs"));
    }

    [Fact]
    public void Bad_quantity_is_skipped_not_guessed()
    {
        var (r, skipped) = ProductionLog.Parse("job,mark,hand,qty\nQW12,INT-C1,L,two\n");
        Assert.Empty(r);
        Assert.Single(skipped);
    }
}
