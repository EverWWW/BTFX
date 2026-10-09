from copy import deepcopy
from pathlib import Path
from docx import Document
from docx.oxml import OxmlElement
from docx.oxml.ns import qn

folder = Path(r'D:\3.code\ai-test\BTFX\BTFX\Development\互联互通')
source = folder / '步态信息采集系统XY-K-BTFX-I互联互通验收单(V1.0.0.1).docx'
target = folder / '步态信息采集系统XY-K-BTFX-I互联互通验收单(V1.0.0.2).docx'
doc = Document(source)


def replace_paragraph(p, text):
    props = deepcopy(p.runs[0]._r.rPr) if p.runs and p.runs[0]._r.rPr is not None else None
    p.clear()
    r = p.add_run(text)
    if props is not None:
        r._r.insert(0, props)


def set_cell(cell, text):
    replace_paragraph(cell.paragraphs[0], text)
    for p in list(cell.paragraphs[1:]):
        p._element.getparent().remove(p._element)


def add_row(table, values):
    table._tbl.append(deepcopy(table.rows[-1]._tr))
    row = table.rows[-1]
    for cell, value in zip(row.cells, values):
        set_cell(cell, value)


def note_before(anchor, text):
    p = doc.add_paragraph()
    p.paragraph_format.space_after = __import__('docx').shared.Pt(6)
    p.add_run(text)
    anchor._element.addprevious(p._element)


add_row(doc.tables[0], ['V1.0.0.2', '2026.09.05', '明确本地状态管理、持久化后应答、模组与平台连接区别；补充故障恢复验收项。', '【待填写】'])
cover_title = next(p for p in doc.paragraphs if p.text == '互联互通功能验收单')
note_before(cover_title, '本版为协议评审与联调稿。平台在线时下发控制指令，上位机负责保存和执行设备状态；平台按钮操作不代表设备已执行成功，须以设备应答为准。')
note_before(cover_title, '已实现：本地锁机与次数授权、状态查询应答、独立存储及备份保护、指令校验。待实现/联调：0x01/0x02/0x03业务上报、0x05报警上报、0x93远程停止及实际平台连接检测。验收结论保持空白。')
note_before(cover_title, '待确认：存货编码、步态评估项目0x01在本型号的登记、导入视频时长编码、次数授权重启清零规则、平台周期状态查询或联网状态接口。')

replacements = {
    '平台在线状态更新': '仅确认模组授时有响应，不据此判定平台在线',
    '不校验授权次数，允许开始新评估。': '不校验授权次数；仍须满足本产品已约定的通信条件才能开始新评估。停用授权不等于停用4G通信检查。',
    '禁止开始新评估；允许患者管理、历史结果查看和报告操作。': '禁止开始新评估，不改变本地锁机或剩余次数；允许患者管理、历史结果查看和报告操作。',
    '授权功能启用时不保留剩余次数，恢复锁定并等待重新授权；授权功能停用状态保持不变。': '当前兼容策略：授权功能启用时重启清零并锁定；停用状态保持不变。参考原文使用“剩余治疗时间”，是否适用于次数授权仍待业务确认。',
    '停用授权功能后允许正常开始评估，并保存该状态；软件或设备重新启动后仍保持授权功能停用。': '停用授权功能后不再限制授权次数，仍检查通信条件。必须先保存停用状态，再回复成功；重启后保留停用状态。保存失败回复0x15失败并禁止新分析。',
    '0x01：步态评估': '0x01：步态评估（沿用参考项目，待平台确认本型号登记）',
    '0xF1：10秒；0xF2：20秒；…；0xFA：100秒。当前软件录制档位使用0xF1、0xF2、0xF3；导入视频按时长向上取整到10秒档，最大0xFA。': '拟沿用0xF1至0xFA表示10至100秒；录制10/20/30秒对应0xF1/0xF2/0xF3。导入视频非整档、超过100秒的编码待平台确认，未确认前不截断冒充实际时长。',
}
seen = set()
paragraphs = list(doc.paragraphs)
for table in doc.tables:
    for row in table.rows:
        for cell in row.cells:
            for p in cell.paragraphs:
                if p._element not in seen:
                    paragraphs.append(p)
                    seen.add(p._element)
for p in paragraphs:
    old = p.text
    text = old
    for a, b in replacements.items():
        text = text.replace(a, b)
    if text != old:
        replace_paragraph(p, text)

general = next(t for t in doc.tables if t.cell(0, 0).text == '注意事项')
add_row(general, ['设备状态归属', '本地管理授权开关、锁机状态和剩余次数。平台在设备在线且通信正常时发送指令；设备保存成功后应答。禁止按平台按钮状态推断本地状态。'])
add_row(general, ['应答与持久化', '0x94/0x95保存成功才回复成功；失败回复失败。0x92的0x12无失败字段，保存失败不发成功应答，并在本地记录原因、禁止新分析。'])
add_row(general, ['状态查询方向', '0x96为平台询问设备，0x16返回设备本地状态；不存在上位机通过本指令查询云端锁机记录的流程。'])

behavior = next(t for t in doc.tables if t.cell(0, 0).text == '场景')
add_row(behavior, ['模组有响应', '0x11/0x91仅确认模组授时响应。收到授时、未知命令或无效帧，不能据此认定平台连接正常。'])
add_row(behavior, ['平台连接暂行判断', '当前仅将通过校验且发送到本设备的0x85/0x88/0x92/0x94/0x95/0x96视为近期平台通信证据，90秒后失效，断开串口立即失效。此为上位机暂行策略，不是已确认的平台心跳协议。'])
add_row(behavior, ['在线检测联调前提', '现有资料未给出独立云端联网查询接口。需平台周期下发0x96（建议30秒，待确认），或模组提供明确联网状态；否则可能实际在线但软件仍提示无法确认连接，不可直接按完整功能验收。'])
add_row(behavior, ['本地文件故障', '独立状态文件通过临时文件刷盘、原子替换及备份保存。主文件损坏时从备份恢复并锁定；两份均不可读时禁止新分析，不恢复为未授权控制的默认状态。'])
add_row(behavior, ['普通配置重置', '已有独立状态文件时，即使普通配置中的fourG.enabled恢复为false，仍启用通信与授权检查；普通设置导入不能修改本地锁机状态。'])
add_row(behavior, ['启动时序', '读取本地状态后开始持续监听。无需等待用户实际开始分析才能接收指令；分析运行中收到0x94拒绝锁机并反馈失败。'])
add_row(behavior, ['输入校验', '校验CRC、帧长度、命令数据长度、保留字节及通道。0x92必须含6字节数据，不完整授权包不可当作不限次数授权。'])

tests = next(t for t in doc.tables if t.cell(0, 0).text == '类别')
for row in tests.rows[1:]:
    texts = [c.text for c in row.cells]
    if texts[1] in ('评估开始', '评估正常完成', '远程停止', '失败不扣次数', '取消不扣次数'):
        set_cell(row.cells[-1], '待联调')
    if texts[1] == '授时及应答':
        set_cell(row.cells[4], '时间字段与CRC正确；仅确认模组响应，不将授时回复视为平台在线')
    if texts[1] == '平台离线':
        set_cell(row.cells[2], '停止有效平台消息超过90秒；另实测断开外网但保留USB')
        set_cell(row.cells[4], '提示无法确认平台连接并禁止新评估；本地锁机状态不变；实网状态检测仍待联调')
    if texts[1] == '断电或重启':
        set_cell(row.cells[-1], '规则待确认')
for values in [
    ['持久化', '保存失败', '模拟状态文件无写权限，下发0x94/0x95/0x92', '双向', '不回复成功；0x94/0x95回复失败，0x92不发0x12；阻止新分析', ''],
    ['持久化', '主文件损坏', '正常写入后破坏主文件并重启', '本地', '从备份恢复并锁定，不自动恢复解锁', ''],
    ['持久化', '两份文件损坏', '同时破坏主文件和备份并重启', '本地', '提示本地状态不可用，禁止新分析，历史功能可用', ''],
    ['持久化', '普通配置重置', '锁机后重置appsettings.json或导入普通设置', '本地', '仍以独立授权文件为准，不自动解除锁机', ''],
    ['校验', '错误通道', '向非0及非配置通道下发授权或解锁', '下行', '忽略，不改变本地状态，不回复成功', ''],
    ['校验', '不完整授权包', '发送CRC正确但数据长度不足的0x92', '下行', '拒绝；不转为不限次数授权', ''],
    ['通信', '仅授时响应', '仅收到有效0x91，不下发平台指令', '双向', '不据此显示平台在线；提示无法确认平台连接', ''],
    ['通信', '断线锁机操作', '设备离线时在平台点击锁机', '下行', '无设备成功应答则不能认定锁机已执行；重连后重新下发并验证', ''],
]:
    add_row(tests, values)

# Keep document-local row boundaries and source page furniture intact.
doc.core_properties.title = '步态信息采集系统XY-K-BTFX-I互联互通验收单'
doc.core_properties.subject = 'V1.0.0.2 本地授权状态管理评审稿'
doc.save(target)
print(target)
