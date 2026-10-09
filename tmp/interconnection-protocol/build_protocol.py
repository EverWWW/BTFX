from copy import deepcopy
from pathlib import Path

from docx import Document
from docx.enum.section import WD_SECTION
from docx.enum.table import WD_CELL_VERTICAL_ALIGNMENT, WD_TABLE_ALIGNMENT
from docx.enum.text import WD_ALIGN_PARAGRAPH
from docx.oxml import OxmlElement
from docx.oxml.ns import qn
from docx.shared import Cm, Pt


OUTPUT = Path(r"D:\3.code\ai-test\BTFX\BTFX\Development\互联互通\步态信息采集系统XY-K-BTFX-I互联互通验收单(V1.0.0.1).docx")


def set_cell_shading(cell, fill):
    tc_pr = cell._tc.get_or_add_tcPr()
    shd = tc_pr.find(qn("w:shd"))
    if shd is None:
        shd = OxmlElement("w:shd")
        tc_pr.append(shd)
    shd.set(qn("w:fill"), fill)


def set_cell_margins(cell, top=70, start=70, bottom=70, end=70):
    tc = cell._tc
    tc_pr = tc.get_or_add_tcPr()
    tc_mar = tc_pr.first_child_found_in("w:tcMar")
    if tc_mar is None:
        tc_mar = OxmlElement("w:tcMar")
        tc_pr.append(tc_mar)
    for margin, value in (("top", top), ("start", start), ("bottom", bottom), ("end", end)):
        node = tc_mar.find(qn(f"w:{margin}"))
        if node is None:
            node = OxmlElement(f"w:{margin}")
            tc_mar.append(node)
        node.set(qn("w:w"), str(value))
        node.set(qn("w:type"), "dxa")


def set_repeat_table_header(row):
    tr_pr = row._tr.get_or_add_trPr()
    tbl_header = OxmlElement("w:tblHeader")
    tbl_header.set(qn("w:val"), "true")
    tr_pr.append(tbl_header)


def prevent_row_split(row):
    tr_pr = row._tr.get_or_add_trPr()
    cant_split = OxmlElement("w:cantSplit")
    tr_pr.append(cant_split)


def apply_run_font(run, size=9, bold=False, color="000000"):
    run.font.name = "宋体"
    run._element.rPr.rFonts.set(qn("w:eastAsia"), "宋体")
    run.font.size = Pt(size)
    run.font.bold = bold
    run.font.color.rgb = __import__("docx").shared.RGBColor.from_string(color)


def set_paragraph_text(paragraph, text, size=9, bold=False, align=WD_ALIGN_PARAGRAPH.LEFT):
    paragraph.clear()
    paragraph.alignment = align
    paragraph.paragraph_format.space_before = Pt(0)
    paragraph.paragraph_format.space_after = Pt(0)
    paragraph.paragraph_format.line_spacing = 1.15
    run = paragraph.add_run(text)
    apply_run_font(run, size=size, bold=bold)
    return paragraph


def set_cell_text(cell, text, size=8.5, bold=False, align=WD_ALIGN_PARAGRAPH.LEFT):
    cell.vertical_alignment = WD_CELL_VERTICAL_ALIGNMENT.CENTER
    set_cell_margins(cell)
    if not cell.paragraphs:
        paragraph = cell.add_paragraph()
    else:
        paragraph = cell.paragraphs[0]
    set_paragraph_text(paragraph, str(text), size=size, bold=bold, align=align)
    for paragraph in cell.paragraphs[1:]:
        paragraph._element.getparent().remove(paragraph._element)


def set_table_borders(table, color="808080", size="4"):
    tbl_pr = table._tbl.tblPr
    borders = tbl_pr.first_child_found_in("w:tblBorders")
    if borders is None:
        borders = OxmlElement("w:tblBorders")
        tbl_pr.append(borders)
    for edge in ("top", "left", "bottom", "right", "insideH", "insideV"):
        element = borders.find(qn(f"w:{edge}"))
        if element is None:
            element = OxmlElement(f"w:{edge}")
            borders.append(element)
        element.set(qn("w:val"), "single")
        element.set(qn("w:sz"), size)
        element.set(qn("w:color"), color)


def style_table(table, header_rows=(0,), widths=None, font_size=8.5):
    table.alignment = WD_TABLE_ALIGNMENT.CENTER
    table.autofit = False
    set_table_borders(table)
    for row_index, row in enumerate(table.rows):
        prevent_row_split(row)
        if row_index in header_rows:
            set_repeat_table_header(row)
        for col_index, cell in enumerate(row.cells):
            if widths and col_index < len(widths):
                cell.width = Cm(widths[col_index])
            if row_index in header_rows:
                set_cell_shading(cell, "E7E6E6")
            for paragraph in cell.paragraphs:
                for run in paragraph.runs:
                    apply_run_font(run, size=font_size, bold=row_index in header_rows)


def add_heading(document, text, level=1):
    paragraph = document.add_paragraph()
    size = 14 if level == 1 else 11
    set_paragraph_text(paragraph, text, size=size, bold=True)
    paragraph.paragraph_format.space_before = Pt(8 if level == 1 else 6)
    paragraph.paragraph_format.space_after = Pt(6)
    paragraph.paragraph_format.keep_with_next = True
    return paragraph


def add_title(document, text):
    paragraph = document.add_paragraph()
    set_paragraph_text(paragraph, text, size=16, bold=True, align=WD_ALIGN_PARAGRAPH.CENTER)
    paragraph.paragraph_format.space_before = Pt(10)
    paragraph.paragraph_format.space_after = Pt(18)
    paragraph.paragraph_format.keep_with_next = True
    return paragraph


def add_note(document, text):
    paragraph = document.add_paragraph()
    set_paragraph_text(paragraph, text, size=9)
    paragraph.paragraph_format.first_line_indent = Cm(0.74)
    paragraph.paragraph_format.space_after = Pt(4)
    return paragraph


def add_simple_table(document, rows, widths=None, header=True, font_size=8.5):
    table = document.add_table(rows=len(rows), cols=len(rows[0]))
    for row_index, values in enumerate(rows):
        for col_index, value in enumerate(values):
            align = WD_ALIGN_PARAGRAPH.CENTER if col_index == 0 or len(str(value)) <= 12 else WD_ALIGN_PARAGRAPH.LEFT
            set_cell_text(table.cell(row_index, col_index), value, size=font_size,
                          bold=header and row_index == 0, align=align)
    style_table(table, header_rows=(0,) if header else (), widths=widths, font_size=font_size)
    document.add_paragraph().paragraph_format.space_after = Pt(2)
    return table


def add_protocol_table(document, title, rows):
    table = document.add_table(rows=2 + len(rows), cols=3)
    merged = table.cell(0, 0).merge(table.cell(0, 2))
    set_cell_text(merged, title, size=9, bold=True, align=WD_ALIGN_PARAGRAPH.CENTER)
    set_cell_shading(merged, "E7E6E6")
    for col, value in enumerate(("描述", "内容", "字节数")):
        set_cell_text(table.cell(1, col), value, size=8.5, bold=True, align=WD_ALIGN_PARAGRAPH.CENTER)
        set_cell_shading(table.cell(1, col), "E7E6E6")
    for row_index, row in enumerate(rows, 2):
        for col_index, value in enumerate(row):
            align = WD_ALIGN_PARAGRAPH.CENTER if col_index != 1 else WD_ALIGN_PARAGRAPH.LEFT
            set_cell_text(table.cell(row_index, col_index), value, size=8.2, align=align)
    style_table(table, header_rows=(0, 1), widths=(3.0, 11.2, 1.6), font_size=8.2)
    document.add_paragraph().paragraph_format.space_after = Pt(2)
    return table


def base_rows(length, channel, command, data_rows):
    return [
        ("帧头", "0xAB 0xBA", "2"),
        ("数据长度", length, "1"),
        ("通道", channel, "1"),
        ("指令", command, "1"),
        *data_rows,
        ("CRC16_H", "CRC16 高 8 位", "1"),
        ("CRC16_L", "CRC16 低 8 位", "1"),
        ("帧尾", "0xCD 0xDC", "2"),
    ]


def add_page_number(paragraph):
    paragraph.alignment = WD_ALIGN_PARAGRAPH.CENTER
    run = paragraph.add_run()
    fld_char1 = OxmlElement("w:fldChar")
    fld_char1.set(qn("w:fldCharType"), "begin")
    instr_text = OxmlElement("w:instrText")
    instr_text.set(qn("xml:space"), "preserve")
    instr_text.text = " PAGE "
    fld_char2 = OxmlElement("w:fldChar")
    fld_char2.set(qn("w:fldCharType"), "end")
    run._r.extend((fld_char1, instr_text, fld_char2))
    apply_run_font(run, size=8)


def configure_document(document):
    section = document.sections[0]
    section.page_width = Cm(21.0)
    section.page_height = Cm(29.7)
    section.top_margin = Cm(2.54)
    section.bottom_margin = Cm(2.54)
    section.left_margin = Cm(2.49)
    section.right_margin = Cm(2.74)
    section.header_distance = Cm(1.25)
    section.footer_distance = Cm(1.25)

    normal = document.styles["Normal"]
    normal.font.name = "宋体"
    normal._element.rPr.rFonts.set(qn("w:eastAsia"), "宋体")
    normal.font.size = Pt(9)

    footer = section.footer
    table = footer.add_table(rows=1, cols=3, width=Cm(15.77))
    table.columns[0].width = Cm(5.0)
    table.columns[1].width = Cm(5.77)
    table.columns[2].width = Cm(5.0)
    set_cell_text(table.cell(0, 0), "", size=8)
    add_page_number(table.cell(0, 1).paragraphs[0])
    set_cell_text(table.cell(0, 2), "FMT137A5", size=8, align=WD_ALIGN_PARAGRAPH.RIGHT)


def add_revision(document):
    add_heading(document, "修订记录", 1)
    add_simple_table(document, [
        ("版本", "日期", "变更", "作者"),
        ("V1.0.0.1", "2026.09.04", "首次制定步态信息采集系统互联互通协议及验收要求。", "【待填写】"),
    ], widths=(2.4, 2.5, 8.0, 2.8), font_size=9)
    document.add_page_break()


def add_acceptance_cover(document):
    add_title(document, "互联互通功能验收单")
    table = document.add_table(rows=8, cols=4)
    values = [
        ("存货编码", "【待填写】", "测试时间", ""),
        ("产品名称", "步态信息采集系统", "机型", "XY-K-BTFX-I"),
        ("协议解析表", "见附件1", "", ""),
        ("功能测试", "", "评估结论", ""),
        ("测试标准", "《互联互通功能测试表》见附件2", "", "□通过  □不通过  □未测试\n测试人员："),
        ("信号强度测试", "", "评估结论", ""),
        ("测试标准", "《4G信号强度测试表》见附件3", "", "□通过  □不通过  □未测试\n测试人员："),
        ("最终测试结果", "综上两项测试，该产品互联互通功能测试结果：\n□通过    □不通过，继续整改\n不通过原因：", "签字", "测试人员：\n项目负责人：\n医联网负责人：\n事业部部长："),
    ]
    for r, row in enumerate(values):
        for c, value in enumerate(row):
            set_cell_text(table.cell(r, c), value, size=9, bold=c in (0, 2))
    table.cell(2, 1).merge(table.cell(2, 3))
    style_table(table, header_rows=(), widths=(2.7, 6.2, 2.5, 4.3), font_size=9)
    document.add_page_break()


def add_protocol_general(document):
    add_heading(document, "附件1 互联互通协议解析表", 1)
    add_heading(document, "设备指令规划区间", 2)
    add_simple_table(document, [
        ("数据流向", "指令起始", "指令结束"),
        ("设备或模组上行数据", "0x00", "0x7F"),
        ("平台或模组下行数据", "0x80", "0xFF"),
    ], widths=(8.0, 3.8, 3.8))
    add_heading(document, "数据内容注意事项", 2)
    add_simple_table(document, [
        ("注意事项", "详细"),
        ("串口参数", "9600 bit/s，8 位数据位，1 位停止位，无奇偶校验。"),
        ("CRC16 校验范围", "从帧头开始并包含帧头，到 CRC16 字段前结束；采用 CRC16 Modbus，初始值 0xFFFF，多项式 0xA001，结果高字节在前、低字节在后。"),
        ("数据长度范围", "从通道字段开始并包含通道，到帧尾结束。数据长度 = 数据字节数 + 6。"),
        ("通道号", "本产品为单业务通道，业务数据默认使用 0x01；全设备控制和公共服务使用 0x00。"),
        ("业务范围", "本产品仅支持评估业务，不包含训练业务。数据1固定为 0x00，数据2固定为 0x01（步态评估）。"),
        ("授权原则", "采用授权次数。0x0000表示不限次数；大于0表示可完成的评估次数。仅正常完成评估扣减1次，失败、取消或停止不扣减。"),
    ], widths=(4.0, 11.6))
    document.add_page_break()


def add_uplink(document):
    add_heading(document, "1 设备上行数据", 1)
    add_simple_table(document, [
        ("描述", "帧头", "数据长度", "通道", "指令", "数据", "CRC16", "帧尾"),
        ("内容", "AB BA", "XX", "XX", "XX", "XX…XX", "CRC_H CRC_L", "CD DC"),
        ("字节数", "2", "1", "1", "1", "n", "2", "2"),
    ], widths=(2.3, 1.8, 2.0, 1.5, 1.5, 2.2, 2.5, 1.8), font_size=7.8)

    add_heading(document, "1.1 评估状态数据上传", 2)
    add_protocol_table(document, "设备评估状态上传 0x01 0x02 0x03", base_rows(
        "0x09 固定长度", "0x01", "0x01：评估开始；0x02：评估正常完成；0x03：用户取消、远程停止或异常终止",
        [
            ("数据1 业务类别", "0x00：评估", "1"),
            ("数据2 评估项目", "0x01：步态评估", "1"),
            ("数据3 计划时长", "0xF1：10秒；0xF2：20秒；…；0xFA：100秒。当前软件录制档位使用0xF1、0xF2、0xF3；导入视频按时长向上取整到10秒档，最大0xFA。", "1"),
        ]))
    add_note(document, "评估开始后上传0x01。分析成功且结果文件保存完成后上传0x02，并扣减一次授权；分析失败、用户取消或远程停止时上传0x03，不扣减授权次数。")
    document.add_page_break()

    add_heading(document, "1.2 设备错误报警上传", 2)
    add_protocol_table(document, "设备错误报警上传 0x05", base_rows(
        "0x07 固定长度", "0x01", "0x05：错误报警",
        [("数据1 错误码", "0x01：4G通讯异常；0x02：视频或算法分析失败；0x03：分析结果保存失败；0x04：采集设备不可用；其他值预留。", "1")]))
    add_heading(document, "1.3 设备软件版本号应答", 2)
    add_protocol_table(document, "设备软件版本号应答 0x08", base_rows(
        "0x0A 固定长度", "按查询通道原样应答", "0x08：软件版本号应答",
        [
            ("数据1", "主版本号，十进制0至9", "1"),
            ("数据2", "次版本号，十进制0至9", "1"),
            ("数据3", "修订版本号，十进制0至9", "1"),
            ("数据4", "构建版本号，十进制0至9", "1"),
        ]))
    document.add_page_break()

    add_heading(document, "1.4 设备查询万年历", 2)
    add_protocol_table(document, "设备万年历查询 0x11", base_rows(
        "0x06 固定长度", "0x00", "0x11：远程授时查询", []))
    add_heading(document, "1.5 设备授权应答", 2)
    add_protocol_table(document, "设备授权应答 0x12", base_rows(
        "0x0C 固定长度", "按授权下发通道原样应答", "0x12：授权应答",
        [
            ("数据1 授权次数", "原样应答平台下发的2字节授权次数；0x0000表示不限次数，其他值按无符号16位整数解析。", "2"),
            ("数据2", "占位保留，默认0x00", "1"),
            ("数据3", "占位保留，默认0x00", "1"),
            ("数据4", "占位保留，默认0x00", "1"),
            ("数据5", "占位保留，默认0x00", "1"),
        ]))
    document.add_page_break()

    add_heading(document, "1.6 设备远程停止应答", 2)
    add_protocol_table(document, "设备远程停止应答 0x13", base_rows(
        "0x08 固定长度", "按停止下发通道原样应答", "0x13：远程停止应答",
        [
            ("数据1", "0x00：停止成功；0x01：停止失败", "1"),
            ("数据2", "占位保留，默认0x00", "1"),
        ]))
    add_heading(document, "1.7 设备锁机应答", 2)
    add_protocol_table(document, "设备锁机应答 0x14", base_rows(
        "0x09 固定长度", "按锁机下发通道原样应答", "0x14：远程锁机应答",
        [
            ("数据1", "0x00：锁机成功；0x01：锁机失败或评估正在运行", "1"),
            ("数据2", "占位保留，默认0x00", "1"),
            ("数据3", "占位保留，默认0x00", "1"),
        ]))
    document.add_page_break()

    add_heading(document, "1.8 设备停用授权功能应答", 2)
    add_protocol_table(document, "设备停用授权功能应答 0x15", base_rows(
        "0x09 固定长度", "按停用下发通道原样应答", "0x15：停用授权功能应答",
        [
            ("数据1", "0x00：停用成功；0x01：停用失败", "1"),
            ("数据2", "占位保留，默认0x00", "1"),
            ("数据3", "占位保留，默认0x00", "1"),
        ]))
    add_heading(document, "1.9 设备当前状态应答", 2)
    add_protocol_table(document, "设备当前状态应答 0x16", base_rows(
        "0x08 固定长度", "0x00", "0x16：设备状态应答",
        [
            ("数据1 授权功能", "0x01：授权功能启用；0x02：授权功能停用", "1"),
            ("数据2 锁机状态", "0x00：授权功能停用；0x01：授权功能启用且锁定；0x02：授权功能启用且解锁", "1"),
        ]))
    document.add_page_break()


def add_downlink(document):
    add_heading(document, "2 平台下行数据", 1)
    add_simple_table(document, [
        ("描述", "帧头", "数据长度", "通道", "指令", "数据", "CRC16", "帧尾"),
        ("内容", "AB BA", "XX", "XX", "XX", "XX…XX", "CRC_H CRC_L", "CD DC"),
        ("字节数", "2", "1", "1", "1", "n", "2", "2"),
    ], widths=(2.3, 1.8, 2.0, 1.5, 1.5, 2.2, 2.5, 1.8), font_size=7.8)
    add_heading(document, "2.1 平台应答设备错误报警", 2)
    add_protocol_table(document, "平台错误报警应答 0x85", base_rows(
        "0x07 固定长度", "与报警通道一致", "0x85：错误报警应答",
        [("数据1", "原样应答设备上传的错误码", "1")]))
    add_heading(document, "2.2 平台查询设备软件版本号", 2)
    add_protocol_table(document, "平台软件版本查询 0x88", base_rows(
        "0x07 固定长度", "0x00：查询整机软件版本", "0x88：软件版本查询",
        [("数据1", "占位保留，默认0x00", "1")]))
    document.add_page_break()

    add_heading(document, "2.3 模组应答万年历", 2)
    add_protocol_table(document, "模组万年历应答 0x91", base_rows(
        "0x0D 固定长度", "0x00", "0x91：远程授时应答",
        [
            ("年", "2字节，高位在前、低位在后，例如0x07 0xEA表示2026年", "2"),
            ("月", "1至12", "1"),
            ("日", "1至31", "1"),
            ("时", "0至23", "1"),
            ("分", "0至59", "1"),
            ("秒", "0至59", "1"),
        ]))
    add_heading(document, "2.4 平台下发设备授权", 2)
    add_protocol_table(document, "平台授权下发 0x92", base_rows(
        "0x0C 固定长度", "0x00：整机；0x01：评估业务通道", "0x92：远程授权",
        [
            ("数据1 授权次数", "2字节无符号整数，高位在前、低位在后。0x0000表示不限次数；大于0表示可正常完成的评估次数。", "2"),
            ("数据2", "占位保留，默认0x00", "1"),
            ("数据3", "占位保留，默认0x00", "1"),
            ("数据4", "占位保留，默认0x00", "1"),
            ("数据5", "占位保留，默认0x00", "1"),
        ]))
    document.add_page_break()

    add_heading(document, "2.5 平台下发远程停止", 2)
    add_protocol_table(document, "平台远程停止下发 0x93", base_rows(
        "0x09 固定长度", "0x00：整机；0x01：评估业务通道", "0x93：远程停止",
        [
            ("数据1", "占位保留，默认0x00", "1"),
            ("数据2", "占位保留，默认0x00", "1"),
            ("数据3", "占位保留，默认0x00", "1"),
        ]))
    add_note(document, "评估运行中收到远程停止指令时，软件请求停止当前分析并上传0x13应答；评估未运行时也应答成功。停止后授权次数不扣减。")
    add_heading(document, "2.6 平台下发设备锁机", 2)
    add_protocol_table(document, "平台设备锁机下发 0x94", base_rows(
        "0x09 固定长度", "0x00：整机；0x01：评估业务通道", "0x94：启用授权功能并锁机",
        [
            ("数据1", "占位保留，默认0x00", "1"),
            ("数据2", "占位保留，默认0x00", "1"),
            ("数据3", "占位保留，默认0x00", "1"),
        ]))
    add_note(document, "空闲状态收到0x94后立即锁定；评估运行中拒绝锁机并应答失败，防止中断正在执行的分析。")
    document.add_page_break()

    add_heading(document, "2.7 平台下发停用授权功能", 2)
    add_protocol_table(document, "平台停用授权功能下发 0x95", base_rows(
        "0x09 固定长度", "0x00：整机；0x01：评估业务通道", "0x95：停用授权功能",
        [
            ("数据1", "占位保留，默认0x00", "1"),
            ("数据2", "占位保留，默认0x00", "1"),
            ("数据3", "占位保留，默认0x00", "1"),
        ]))
    add_note(document, "停用授权功能后允许正常开始评估，并保存该状态；软件或设备重新启动后仍保持授权功能停用。")
    add_heading(document, "2.8 平台下发设备状态查询", 2)
    add_protocol_table(document, "平台设备状态查询 0x96", base_rows(
        "0x07 固定长度", "0x00", "0x96：设备状态查询",
        [("数据1", "占位保留，默认0x00", "1")]))
    document.add_page_break()


def add_behavior(document):
    add_heading(document, "3 授权与业务处理规则", 1)
    add_simple_table(document, [
        ("场景", "处理规则"),
        ("授权功能停用", "不校验授权次数，允许开始新评估。"),
        ("授权功能启用且锁定", "禁止开始新评估；允许患者管理、历史结果查看和报告查看、导出、打印。"),
        ("4G模组离线或平台通信超时", "禁止开始新评估；允许患者管理、历史结果查看和报告操作。"),
        ("收到授权次数0", "解锁并进入不限次数状态，正常完成评估不扣减、不自动锁定。"),
        ("收到授权次数N", "解锁并保存N次授权。每次正常完成评估后扣减1次；剩余次数为0时自动锁定。"),
        ("分析失败或用户取消", "不扣减授权次数，上传停止状态；用户可在剩余授权有效时重新开始。"),
        ("软件或设备重新启动", "授权功能启用时不保留剩余次数，恢复锁定并等待重新授权；授权功能停用状态保持不变。"),
        ("运行中收到锁机", "拒绝本次锁机并应答失败，当前评估继续执行。"),
        ("运行中收到远程停止", "请求停止当前评估，应答停止结果，且不扣减授权次数。"),
    ], widths=(4.6, 11.0), font_size=9)
    add_note(document, "本协议不定义训练业务，不接收训练项目或训练参数。0x90参数下发和0x10参数应答在本产品中不启用。")
    document.add_page_break()


def add_test_table(document):
    add_heading(document, "附件2 互联互通功能测试表", 1)
    rows = [
        ("类别", "检测项目", "检测方法", "方向", "参照标准", "检测结论"),
        ("通讯", "串口连接", "连接4G模组并启动软件", "双向", "9600 bit/s，8N1；软件能识别指定串口且无异常断连", ""),
        ("公共服务", "授时及应答", "设备上传0x11，模组下发0x91", "双向", "时间数据格式、长度和CRC正确，平台在线状态更新", ""),
        ("公共服务", "软件版本查询", "平台下发0x88", "双向", "设备上传0x08，4个版本数字与当前软件版本一致", ""),
        ("授权控制", "停用授权功能", "平台下发0x95", "双向", "设备上传0x15成功应答；允许开始评估；重启后仍保持停用", ""),
        ("授权控制", "启用并锁机", "空闲时平台下发0x94", "双向", "设备上传0x14成功应答；禁止开始新评估；历史患者、结果和报告仍可查看", ""),
        ("授权控制", "单次授权", "平台下发0x92，授权次数为0x0001", "双向", "设备上传0x12；允许完成1次评估；成功后次数归零并锁机", ""),
        ("授权控制", "多次授权", "平台下发0x92，授权次数为0x0002", "双向", "第1次成功后剩余1次且保持解锁；第2次成功后锁机", ""),
        ("授权控制", "不限次数授权", "平台下发0x92，授权次数为0x0000", "双向", "可连续完成多次评估且不自动锁定", ""),
        ("授权控制", "失败不扣次数", "授权1次后使用无效视频使分析失败", "上行", "上传0x03或0x05；剩余次数仍为1，可重新开始评估", ""),
        ("授权控制", "取消不扣次数", "授权1次后手动停止分析", "上行", "上传0x03；剩余次数仍为1，可重新开始评估", ""),
        ("授权控制", "断电或重启", "授权后重启软件或整机", "本地", "授权功能启用时恢复锁机，剩余次数不保留，需要重新授权", ""),
        ("状态", "设备状态查询", "平台下发0x96", "双向", "设备上传0x16，授权功能状态和锁机状态与界面行为一致", ""),
        ("业务", "评估开始", "在有效授权下开始步态分析", "上行", "上传0x01，数据1=0x00，数据2=0x01，数据3与视频计划时长相符", ""),
        ("业务", "评估正常完成", "等待分析成功并保存结果", "上行", "上传0x02；有限授权次数扣减1次", ""),
        ("业务", "远程停止", "评估运行中平台下发0x93", "双向", "设备停止评估并上传0x13；不扣减授权次数", ""),
        ("业务", "运行中锁机", "评估运行中平台下发0x94", "双向", "设备上传0x14失败应答，当前评估不中断", ""),
        ("异常", "模组离线", "拔除4G模组后尝试开始评估", "本地", "禁止开始新评估并给出明确提示；历史功能可用", ""),
        ("异常", "平台离线", "中断平台通信并等待心跳超时", "本地", "禁止开始新评估并给出明确提示；历史功能可用", ""),
        ("异常", "CRC错误", "下发CRC错误的数据帧", "下行", "设备丢弃错误帧，不改变授权及锁机状态", ""),
    ]
    table = add_simple_table(document, rows, widths=(1.8, 2.8, 4.4, 1.5, 4.8, 1.4), font_size=7.3)
    set_repeat_table_header(table.rows[0])
    document.add_page_break()


def add_signal_test(document):
    add_heading(document, "附件3 信号强度测试表", 1)
    add_note(document, "要求：样机安装完成后进行整机测试。每次测试前断电重启，时间间隔不低于30秒；共测试10次，每次信号强度高于13为合格。")
    rows = [("序号", "测试时间", "测试地点", "测试人", "信号强度")]
    rows.extend((str(index), "", "", "", "") for index in range(1, 11))
    rows.append(("测试结论", "", "", "", ""))
    table = add_simple_table(document, rows, widths=(2.0, 3.8, 3.4, 3.4, 3.2), font_size=9)
    table.cell(len(rows) - 1, 1).merge(table.cell(len(rows) - 1, 4))
    document.add_paragraph()


def main():
    OUTPUT.parent.mkdir(parents=True, exist_ok=True)
    document = Document()
    configure_document(document)
    add_revision(document)
    add_acceptance_cover(document)
    add_protocol_general(document)
    add_uplink(document)
    add_downlink(document)
    add_behavior(document)
    add_test_table(document)
    add_signal_test(document)
    document.settings.odd_and_even_pages_header_footer = False
    document.save(OUTPUT)
    print(OUTPUT)


if __name__ == "__main__":
    main()
