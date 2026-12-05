"""Generate the two bilingual, A4 landscape Item Selling RDLC layouts."""
from pathlib import Path
import uuid
import xml.etree.ElementTree as ET

NS = "http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition"
RD = "http://schemas.microsoft.com/SQLServer/reporting/reportdesigner"
ET.register_namespace("", NS)
ET.register_namespace("rd", RD)


def node(parent, tag, value=None, **attrs):
    result = ET.SubElement(parent, "{" + NS + "}" + tag, attrs)
    if value is not None:
        result.text = str(value)
    return result


def localized(english, arabic):
    return '=IIF(Parameters!Arabic.Value, "' + arabic + '", "' + english + '")'


def textbox(parent, name, value, width=None, top=None, left=0, height=0.28,
            size=9, bold=False, color="#24364B", background=None, align="Left", fmt=None, direction=None):
    box = node(parent, "Textbox", Name=name)
    node(box, "CanGrow", "true")
    node(box, "KeepTogether", "true")
    paragraph = node(node(box, "Paragraphs"), "Paragraph")
    run = node(node(paragraph, "TextRuns"), "TextRun")
    node(run, "Value", value)
    run_style = node(run, "Style")
    node(run_style, "FontFamily", "Arial")
    node(run_style, "FontSize", f"{size}pt")
    node(run_style, "Color", color)
    if bold:
        node(run_style, "FontWeight", "Bold")
    if fmt:
        node(run_style, "Format", fmt)
    paragraph_style = node(paragraph, "Style")
    node(paragraph_style, "TextAlign", align)
    if width is not None:
        for tag, val in [("Top", top or 0), ("Left", left), ("Height", height), ("Width", width)]:
            node(box, tag, f"{val}in")
    style = node(box, "Style")
    border = node(style, "Border")
    node(border, "Style", "None")
    if background:
        node(style, "BackgroundColor", background)
    node(style, "VerticalAlign", "Middle")
    node(style, "Direction", direction or '=IIF(Parameters!Arabic.Value, "RTL", "LTR")')
    node(style, "NumeralLanguage", "en-US")
    node(style, "NumeralVariant", "1")
    for tag in ["PaddingLeft", "PaddingRight"]:
        node(style, tag, "5pt")
    for tag in ["PaddingTop", "PaddingBottom"]:
        node(style, tag, "5pt")
    return box


def generate(slow):
    root = ET.Element("{" + NS + "}Report")
    node(root, "AutoRefresh", 0)
    source = node(node(root, "DataSources"), "DataSource", Name="POSDataSet")
    connection = node(source, "ConnectionProperties")
    node(connection, "DataProvider", "System.Data.DataSet")
    node(connection, "ConnectString", "/* Local Connection */")
    ET.SubElement(source, "{" + RD + "}DataSourceID").text = str(uuid.uuid4())
    dataset = node(node(root, "DataSets"), "DataSet", Name="ItemSellingData")
    query = node(dataset, "Query")
    node(query, "DataSourceName", "POSDataSet")
    node(query, "CommandText", "/* Data supplied by ItemSellingReport */")
    fields = node(dataset, "Fields")
    for name, kind in [("Rank", "Int32"), ("ProductCode", "String"), ("ItemName", "String"),
                       ("SoldQty", "Decimal"), ("ReturnQty", "Decimal"), ("NetQty", "Decimal"),
                       ("NetSales", "Decimal"), ("LastSale", "DateTime")]:
        field = node(fields, "Field", Name=name)
        node(field, "DataField", name)
        ET.SubElement(field, "{" + RD + "}TypeName").text = "System." + kind
    section = node(node(root, "ReportSections"), "ReportSection")
    body = node(section, "Body")
    items = node(body, "ReportItems")
    accent = "#A96726" if slow else "#176B70"
    textbox(items, "Summary", '=IIF(Parameters!Arabic.Value, "الأصناف المعروضة: ", "ITEMS SHOWN: ") & CountRows("ItemSellingData") & "    |    " & IIF(Parameters!Arabic.Value, "صافي الكمية: ", "NET UNITS: ") & Format(Sum(Fields!NetQty.Value, "ItemSellingData"), "N3") & "    |    " & IIF(Parameters!Arabic.Value, "صافي القيمة: ", "NET ITEM VALUE: ") & Format(Sum(Fields!NetSales.Value, "ItemSellingData"), "N3")',
            10.68, top=0, height=0.43, bold=True, background="#F0F4F7", color=accent)
    table = node(items, "Tablix", Name="ItemSellingTable")
    table_body = node(table, "TablixBody")
    columns = [(.48, "Rank", "#", "الترتيب"), (1.25, "ProductCode", "ITEM CODE", "كود الصنف"),
               (3.1, "ItemName", "ITEM NAME", "اسم الصنف"), (1.02, "SoldQty", "SOLD UNITS", "الكمية المباعة"),
               (1.02, "ReturnQty", "RETURN UNITS", "الكمية المرتجعة"), (1.02, "NetQty", "NET UNITS", "صافي الكمية"),
               (1.36, "NetSales", "NET ITEM VALUE", "صافي قيمة الصنف"), (1.43, "LastSale", "LAST SALE *", "آخر بيع *")]
    column_nodes = node(table_body, "TablixColumns")
    for width, *_ in columns:
        node(node(column_nodes, "TablixColumn"), "Width", f"{width}in")
    rows = node(table_body, "TablixRows")
    for row_kind, row_height in [("Header", .4), ("Detail", .32), ("Total", .38)]:
        row = node(rows, "TablixRow")
        node(row, "Height", f"{row_height}in")
        cells = node(row, "TablixCells")
        for index, (_, field, en, ar) in enumerate(columns):
            cell = node(node(cells, "TablixCell"), "CellContents")
            numeric = field in ("SoldQty", "ReturnQty", "NetQty", "NetSales")
            value = localized(en, ar) if row_kind == "Header" else "=Fields!" + field + ".Value"
            if row_kind == "Detail" and field == "LastSale":
                value = '=IIF(IsNothing(Fields!LastSale.Value), "—", Format(Fields!LastSale.Value, "dd-MM-yyyy"))'
            if row_kind == "Total":
                value = '=Sum(Fields!' + field + '.Value)' if numeric else (localized("SHOWN TOTAL", "إجمالي المعروض") if field == "ItemName" else "")
            textbox(cell, row_kind + field, value, size=8 if row_kind == "Header" else 9,
                    bold=row_kind != "Detail" or field == "NetQty", color="White" if row_kind == "Header" else "#24364B",
                    background=accent if row_kind == "Header" else ("#EAF0F4" if row_kind == "Total" else '=IIF(RowNumber(Nothing) Mod 2 = 0, "#F5F7FA", "White")'),
                    align="Right" if numeric else ("Center" if field in ("Rank", "LastSale") else '=IIF(Parameters!Arabic.Value, "Right", "Left")'),
                    fmt="N3" if numeric and row_kind != "Header" else None,
                    direction="LTR" if row_kind != "Header" and field != "ItemName" else None)
    members = node(node(table, "TablixColumnHierarchy"), "TablixMembers")
    for _ in columns:
        node(members, "TablixMember")
    members = node(node(table, "TablixRowHierarchy"), "TablixMembers")
    header = node(members, "TablixMember")
    node(header, "KeepWithGroup", "After")
    node(header, "RepeatOnNewPage", "true")
    node(header, "FixedData", "true")
    detail = node(members, "TablixMember")
    node(detail, "Group", Name="ItemDetails")
    total = node(members, "TablixMember")
    node(total, "KeepWithGroup", "Before")
    node(table, "DataSetName", "ItemSellingData")
    node(table, "NoRowsMessage", localized("No matching items for this branch and period.", "لا توجد أصناف مطابقة لهذا الفرع والفترة."))
    node(table, "Top", "0.58in")
    node(table, "Left", "0in")
    node(table, "Height", "1.1in")
    node(table, "Width", "10.68in")
    node(table, "Style")
    node(body, "Height", "1.8in")
    node(body, "Style")
    node(section, "Width", "10.68in")
    page = node(section, "Page")
    header = node(page, "PageHeader")
    node(header, "Height", "1.48in")
    node(header, "PrintOnFirstPage", "true")
    node(header, "PrintOnLastPage", "true")
    header_items = node(header, "ReportItems")
    textbox(header_items, "Brand", "DAR AL EZWAH", 7, top=0, size=11, bold=True, color=accent)
    textbox(header_items, "Category", localized("ITEM SELLING REPORT", "تقرير مبيعات الأصناف"), 3.68, top=0, left=7, align="Right", size=9, color="#64748B")
    textbox(header_items, "Title", "=Parameters!Heading.Value", 10.68, top=.29, height=.42, size=21, bold=True, color=accent)
    textbox(header_items, "Branch", '=IIF(Parameters!Arabic.Value, "الفرع: ", "BRANCH: ") & Parameters!Branch.Value', 6.2, top=.76, size=10)
    textbox(header_items, "Period", '=Parameters!Period.Value', 4.48, top=.76, left=6.2, align="Right", size=10, direction="LTR")
    textbox(header_items, "Selection", "=Parameters!Selection.Value", 10.68, top=1.1, size=9, color="#64748B")
    node(header, "Style")
    footer = node(page, "PageFooter")
    node(footer, "Height", ".86in")
    node(footer, "PrintOnFirstPage", "true")
    node(footer, "PrintOnLastPage", "true")
    footer_items = node(footer, "ReportItems")
    textbox(footer_items, "Notes", localized("Base units = quantity × recorded packing. Returns deducted; cancelled bills excluded. Value = signed line totals. * Last sale within selected period.", "الوحدات الأساسية = الكمية × التعبئة المسجلة. تُخصم المرتجعات وتُستبعد الفواتير الملغاة. القيمة من تفاصيل المعاملات. * آخر بيع خلال الفترة المحددة."),
            10.68, top=0, height=.38, size=8, color="#64748B")
    textbox(footer_items, "Generated", '=IIF(Parameters!Arabic.Value, "إعداد: ", "Prepared by: ") & Parameters!GeneratedBy.Value & "  |  " & Format(Globals!ExecutionTime, "dd-MM-yyyy HH:mm")',
            8.68, top=.43, size=8, color="#64748B")
    textbox(footer_items, "PageNumber", '=IIF(Parameters!Arabic.Value, "صفحة ", "Page ") & Globals!PageNumber & " / " & Globals!TotalPages',
            2, top=.43, left=8.68, size=8, align="Right", color="#64748B")
    node(footer, "Style")
    for tag, value in [("PageHeight", "8.27in"), ("PageWidth", "11.69in"), ("LeftMargin", ".5in"),
                       ("RightMargin", ".5in"), ("TopMargin", ".35in"), ("BottomMargin", ".35in")]:
        node(page, tag, value)
    node(page, "Style")
    params = node(root, "ReportParameters")
    for name in ["Heading", "Branch", "Period", "Selection", "Arabic", "GeneratedBy"]:
        param = node(params, "ReportParameter", Name=name)
        node(param, "DataType", "Boolean" if name == "Arabic" else "String")
        if name != "Arabic":
            node(param, "AllowBlank", "true")
        node(param, "Prompt", name)
    node(root, "ConsumeContainerWhitespace", "true")
    ET.SubElement(root, "{" + RD + "}ReportUnitType").text = "Inch"
    ET.SubElement(root, "{" + RD + "}ReportID").text = str(uuid.uuid4())
    ET.indent(root, space="  ")
    path = Path(__file__).resolve().parents[1] / "Reports" / ("SlowSellingItems.rdlc" if slow else "TopSellingItems.rdlc")
    ET.ElementTree(root).write(path, encoding="utf-8", xml_declaration=True)
    print(path.name)


if __name__ == "__main__":
    generate(False)
    generate(True)
