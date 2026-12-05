"""Derive the item purchase layout from the established Item Selling report style."""
from pathlib import Path
import xml.etree.ElementTree as ET
import uuid
import os

ROOT = Path(os.environ.get('ITEM_PURCHASE_ROOT', Path(__file__).resolve().parents[1]))
NS = 'http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition'
RD = 'http://schemas.microsoft.com/SQLServer/reporting/reportdesigner'
ET.register_namespace('', NS)
ET.register_namespace('rd', RD)
tree = ET.parse(ROOT / 'Reports/TopSellingItems.rdlc')
root = tree.getroot()
tags = {'r': NS}
mapping = {'ProductCode': 'Barcode', 'SoldQty': 'PurchaseQty', 'ReturnQty': 'FreeQty',
           'NetQty': 'AverageCost', 'NetSales': 'PurchaseAmount', 'LastSale': 'LastPurchase',
           'ItemSellingData': 'ItemPurchaseData', 'ItemSellingTable': 'ItemPurchaseTable'}
for element in root.iter():
    if element.text:
        for old, new in mapping.items():
            element.text = element.text.replace(old, new)
    for key, value in list(element.attrib.items()):
        for old, new in mapping.items():
            value = value.replace(old, new)
        element.set(key, value)

fields = root.find('.//r:Fields', tags)
for name in ['ProductCode', 'UOM', 'Packing']:
    field = ET.SubElement(fields, '{'+NS+'}Field', Name=name)
    ET.SubElement(field, '{'+NS+'}DataField').text = name
    ET.SubElement(field, '{'+RD+'}TypeName').text = 'System.String'

def value(name, text):
    root.find('.//r:Textbox[@Name="'+name+'"]//r:Value', tags).text = text

def localized(en, ar):
    return '=IIF(Parameters!Arabic.Value, "'+ar+'", "'+en+'")'

value('Summary', '=IIF(Parameters!Arabic.Value, "عدد الأصناف والتعبئات: ", "ITEM / PACKING ROWS: ") & CountRows("ItemPurchaseData") & "    |    " & IIF(Parameters!Arabic.Value, "قيمة المشتريات: ", "PURCHASE VALUE: ") & Format(Sum(Fields!PurchaseAmount.Value, "ItemPurchaseData"), "N3")')
value('HeaderBarcode', localized('BARCODE', 'الباركود'))
value('HeaderPurchaseQty', localized('PURCHASE QTY', 'كمية الشراء'))
value('HeaderFreeQty', localized('FREE QTY', 'الكمية المجانية'))
value('HeaderAverageCost', localized('AVG. COST', 'متوسط التكلفة'))
value('HeaderPurchaseAmount', localized('PURCHASE VALUE', 'قيمة المشتريات'))
value('HeaderLastPurchase', localized('LAST PURCHASE', 'آخر شراء'))
value('DetailItemName', '=Fields!ItemName.Value & vbCrLf & Fields!UOM.Value & IIF(Fields!Packing.Value = "", "", " / " & Fields!Packing.Value)')
for name in ['TotalPurchaseQty', 'TotalFreeQty', 'TotalAverageCost']:
    value(name, '')
value('Category', localized('ITEM WISE PURCHASE REPORT', 'تقرير المشتريات حسب الصنف'))
value('Notes', localized('Purchases only. Quantities use recorded unit / packing. Average cost = line value / purchased quantity. Invoice-level adjustments and purchase returns excluded.', 'المشتريات فقط. الكميات حسب الوحدة والتعبئة المسجلة. متوسط التكلفة = قيمة الشراء / الكمية. لا تشمل تعديلات الفاتورة أو مرتجعات المشتريات.'))
root.find('{'+RD+'}ReportID').text = str(uuid.uuid5(uuid.NAMESPACE_URL, 'POS/ItemWisePurchaseReport'))
# Match the existing invoice-summary report: boxed company/filter header and grey grid.
section = root.find('.//r:ReportSection', tags)
body = section.find('r:Body', tags)
report_items = body.find('r:ReportItems', tags)
report_items.remove(report_items.find('r:Textbox[@Name="Summary"]', tags))
table = report_items.find('r:Tablix', tags)
table.find('r:Top', tags).text = '0in'
for box in table.findall('.//r:Textbox', tags):
    name = box.get('Name')
    style = box.find('r:Style', tags)
    border = style.find('r:Border', tags)
    border.find('r:Style', tags).text = 'Solid'
    ET.SubElement(border, '{'+NS+'}Color').text = 'Black'
    ET.SubElement(border, '{'+NS+'}Width').text = '0.5pt'
    background = style.find('r:BackgroundColor', tags)
    background.text = '#D9D9D9' if name.startswith(('Header', 'Total')) else 'White'
    for tag in ['PaddingLeft', 'PaddingRight', 'PaddingTop', 'PaddingBottom']:
        style.find('r:'+tag, tags).text = '2pt'
    for run_style in box.findall('.//r:TextRun/r:Style', tags):
        run_style.find('r:Color', tags).text = 'Black'
        run_style.find('r:FontSize', tags).text = '9pt'
value('TotalItemName', localized('Net Total', 'الإجمالي'))
for row in table.findall('.//r:TablixRows/r:TablixRow', tags):
    row.find('r:Height', tags).text = '0.25in'
body.find('r:Height', tags).text = '1in'
page = section.find('r:Page', tags)
header = page.find('r:PageHeader', tags)
header.find('r:Height', tags).text = '1.22in'
header_items = header.find('r:ReportItems', tags)
header_items.clear()

def element(parent, tag, text=None, **attributes):
    item = ET.SubElement(parent, '{'+NS+'}'+tag, attributes)
    if text is not None: item.text = str(text)
    return item

def classic_text(parent, name, expression, top, left, width, height, size=10, bold=False, align='Left', border=False, direction=None):
    box = element(parent, 'Textbox', Name=name)
    element(box, 'CanGrow', 'true')
    element(box, 'KeepTogether', 'true')
    paragraph = element(element(box,'Paragraphs'),'Paragraph')
    run = element(element(paragraph,'TextRuns'),'TextRun')
    element(run,'Value',expression)
    runstyle = element(run,'Style')
    element(runstyle,'FontFamily','Arial')
    element(runstyle,'FontSize',str(size)+'pt')
    element(runstyle,'Color','Black')
    if bold: element(runstyle,'FontWeight','Bold')
    element(element(paragraph,'Style'),'TextAlign',align)
    for tag, text in [('Top',top),('Left',left),('Height',height),('Width',width)]: element(box,tag,str(text)+'in')
    style = element(box,'Style')
    b = element(style,'Border')
    element(b,'Style','Solid' if border else 'None')
    if border:
        element(b,'Color','Black'); element(b,'Width','0.5pt')
    element(style,'VerticalAlign','Middle')
    element(style,'Direction',direction or '=IIF(Parameters!Arabic.Value, "RTL", "LTR")')
    for padding in ['PaddingLeft','PaddingRight','PaddingTop','PaddingBottom']: element(style,padding,'2pt')
    return box

frame = element(header_items,'Rectangle',Name='CompanyFilterFrame')
frame_items = element(frame,'ReportItems')
classic_text(frame_items,'CompanyTitle','=Parameters!CompanyName.Value',0.02,0.01,10.66,0.33,20,True,'Center')
classic_text(frame_items,'CompanyAddress','=Parameters!CompanyAddress.Value',0.37,0.01,10.66,0.24,11,False,'Center')
classic_text(frame_items,'ReportHeading','=Parameters!Heading.Value & IIF(Parameters!Arabic.Value, " (ملخص)", " (Summary)")',0.68,0,6.48,0.26,12,True,border=True)
classic_text(frame_items,'StoreLabel',localized('Store','المتجر'),0.94,0,0.65,0.26,10,True,'Right',True)
classic_text(frame_items,'StoreValue','=Replace(Parameters!Branch.Value, " — ", " / ")',0.94,0.65,5.83,0.26,10,True,border=True)
classic_text(frame_items,'FromLabel',localized('Date','من'),0.68,6.48,0.5,0.26,10,True,border=True)
classic_text(frame_items,'FromValue','=Split(Parameters!Period.Value, " — ")(0)',0.68,6.98,1.6,0.26,10,True,'Center',True,'LTR')
classic_text(frame_items,'ToLabel',localized('To','إلى'),0.68,8.58,0.5,0.26,10,True,border=True)
classic_text(frame_items,'ToValue','=Split(Parameters!Period.Value, " — ")(1)',0.68,9.08,1.6,0.26,10,True,'Center',True,'LTR')
classic_text(frame_items,'ItemLabel',localized('Item','الصنف'),0.94,6.48,0.5,0.26,10,True,border=True)
classic_text(frame_items,'ItemValue','=Parameters!Selection.Value',0.94,6.98,3.7,0.26,9,False,border=True)
element(frame,'KeepTogether','true')
for tag,text in [('Top','0in'),('Left','0in'),('Height','1.2in'),('Width','10.68in')]: element(frame,tag,text)
frame_style = element(frame,'Style')
border = element(frame_style,'Border'); element(border,'Style','Solid'); element(border,'Color','Black'); element(border,'Width','1pt')
for name,default in [('CompanyName','DAR AL EZWAH'),('CompanyAddress','')]:
    parameter = element(root.find('r:ReportParameters',tags),'ReportParameter',Name=name)
    element(parameter,'DataType','String'); element(parameter,'AllowBlank','true')
    element(element(element(parameter,'DefaultValue'),'Values'),'Value',default)
    element(parameter,'Prompt',name)
# Keep the designer's parameter panel synchronized with all report parameters.
parameter_layout = root.find('r:ReportParametersLayout', tags)
if parameter_layout is None:
    parameter_layout = ET.SubElement(root, '{'+NS+'}ReportParametersLayout')
parameter_layout.clear()
grid = ET.SubElement(parameter_layout, '{'+NS+'}GridLayoutDefinition')
parameter_names = [p.get('Name') for p in root.find('r:ReportParameters', tags)]
ET.SubElement(grid, '{'+NS+'}NumberOfColumns').text = '4'
ET.SubElement(grid, '{'+NS+'}NumberOfRows').text = str((len(parameter_names) + 3) // 4)
cells = ET.SubElement(grid, '{'+NS+'}CellDefinitions')
for index, name in enumerate(parameter_names):
    cell = ET.SubElement(cells, '{'+NS+'}CellDefinition')
    ET.SubElement(cell, '{'+NS+'}ColumnIndex').text = str(index % 4)
    ET.SubElement(cell, '{'+NS+'}RowIndex').text = str(index // 4)
    ET.SubElement(cell, '{'+NS+'}ParameterName').text = name
ET.indent(root, space='  ')
tree.write(Path(os.environ.get('ITEM_PURCHASE_OUTPUT', ROOT / 'Reports/ItemWisePurchaseReport.rdlc')), encoding='utf-8', xml_declaration=True)
print('ItemWisePurchaseReport.rdlc generated')
