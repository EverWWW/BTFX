from copy import deepcopy
from pathlib import Path
from docx import Document
from docx.enum.text import WD_ALIGN_PARAGRAPH
from docx.enum.style import WD_STYLE_TYPE
from docx.shared import Pt, RGBColor
from docx.oxml.ns import qn

root = Path(__file__).resolve().parent
doc = Document(root / 'reference.docx')
if 'Title' not in doc.styles:
    doc.styles.add_style('Title', WD_STYLE_TYPE.PARAGRAPH)
original = list(doc.paragraphs)
title_template = deepcopy(original[0]._p)
heading_template = deepcopy(original[1]._p)
body_templates = {}
for p in original:
    if p._p.pPr is not None and p._p.pPr.numPr is not None:
        body_templates.setdefault(p._p.pPr.numPr.numId.val, deepcopy(p._p))
sections = [
    ('操作流程', [
        '将台车放置在平整、干燥的地面上并固定；展开两个三脚架，装好相机并锁紧各处固定件。',
        '将两台相机分别布置在步行方向的侧面和正面，三脚架及线缆避开行走通道，保持测量区域通畅。',
        '按说明书连接相机、配套附件及一体机，检查连接牢固后接通电源，启动一体机并登录软件。',
        '在患者选择界面选择或新增患者，核对姓名、身高等信息；进入“测量评估”，新建本次测量。',
        '选择双视角模式，点击“打开视频采集”；核对侧面、正面画面，调整相机位置与方向，使全身及双脚清晰可见。',
        '选择合适的分辨率、帧率和录制时长，点击“开始录制”；按5秒倒计时提示，在操作人员指导下完成自然行走。',
        '录制结束后等待视频处理完成，点击“确定”载入视频；已有视频也可通过“选择文件”分别导入侧面和正面视频。',
        '进入“回放检查”，检查画面方向、清晰度、全身可见情况及两路动作同步情况；不符合要求时重新采集。',
        '确认视频无误后开始分析，等待分析完成；通过“查看分析详情”查看参数、曲线和视频，并通过报告预览导出或打印报告。',
        '使用结束后确认数据已保存，退出软件，正常关闭一体机，再关闭设备电源，整理线缆及附件。',
    ]),
    ('常规保养', [
        '清洁、维护及重新连接线缆前，先停止采集并关闭设备电源。外壳用干净软布擦拭，避免液体进入设备。',
        '相机镜头使用适用的镜头清洁用品轻柔清洁，勿用手触摸或用粗糙材料擦拭。',
        '定期检查相机固定件、三脚架、台车及线缆；线缆不得过度弯折、拉扯或受重物挤压。',
        '定期备份患者及测量数据，检查存储空间；清理视频或分析文件前，应确认数据已备份且不再需要。',
        '长期不用时，关闭电源并拔下电源插头，整理附件并防尘保存；维护要求按使用说明书执行。',
    ]),
    ('注意事项', [
        '使用前认真阅读说明书，由熟悉设备操作的人员使用；本卡仅作操作提示，不能替代使用说明书。',
        '测量前确认受测者能够安全完成行走，必要时安排人员保护；出现不适或站立不稳时立即停止测量。',
        '保持光照均匀、背景简洁，避免其他人员进入画面或遮挡受测者；尽量使有效行走过程中的全身及双脚保持在视野内。',
        '录制时不要移动相机、三脚架或台车，不要拔插线缆；录制、视频处理及分析过程中，不要强制关机或断电。',
        '采集及分析异常时先检查提示信息和原始视频，必要时重新采集；不得将明显异常的结果直接作为评估依据。',
        '使用配套附件并按说明书接线，禁止私自拆卸或维修；妥善保管患者资料，导出和备份时注意隐私保护。',
    ]),
    ('应急措施', [
        '受测者出现不适或跌倒风险时，立即停止行走并协助其到安全位置，再停止录制或分析。',
        '设备出现异味、烟雾、火花或异常发热时，在确保人员安全的前提下立即切断电源，停止使用。',
        '软件或采集异常时，先确保受测者安全，记录提示信息并保存日志；故障未排除时标识“故障停用”，联系售后处理。',
    ]),
]

for p in original:
    doc._element.body.remove(p._p)

def add(template, text, size, bold=False, title=False):
    element = deepcopy(template)
    doc._element.body.insert(len(doc._element.body) - 1, element)
    p = doc.paragraphs[-1]
    p.clear()
    if title:
        p.style = doc.styles['Title']
        p.alignment = WD_ALIGN_PARAGRAPH.CENTER
        p.paragraph_format.first_line_indent = Pt(0)
        ind = p._p.pPr.find(qn('w:ind'))
        if ind is not None and qn('w:firstLineChars') in ind.attrib:
            del ind.attrib[qn('w:firstLineChars')]
    p.paragraph_format.space_before = Pt(0)
    p.paragraph_format.space_after = Pt(0)
    p.paragraph_format.keep_with_next = bold
    p.paragraph_format.widow_control = True
    r = p.add_run(text)
    r.font.name = '宋体'
    r._element.get_or_add_rPr().rFonts.set(qn('w:eastAsia'), '宋体')
    r.font.size = Pt(size)
    r.font.bold = bold
    r.font.color.rgb = RGBColor(0, 0, 0)

add(title_template, '步态信息采集系统XY-K-BTFX-I', 10.5, True, True)
for (heading, items), template in zip(sections, body_templates.values()):
    add(heading_template, heading, 10.5, True)
    for item in items:
        add(template, item, 9)
doc.core_properties.title = '步态信息采集系统XY-K-BTFX-I操作流程卡'
doc.core_properties.subject = '双相机及台车式一体机系统操作流程'
doc.core_properties.author = ''
doc.core_properties.last_modified_by = ''
output = root.parent.parent / 'output' / '操作流程卡_20260930' / '步态信息采集系统XY-K-BTFX-I操作流程卡.docx'
doc.save(output)
assert len(sections) == len(body_templates)
all_text = '\n'.join(p.text for p in doc.paragraphs)
assert not any(s in all_text for s in ['大恒', '云犀', '机械臂', 'XY-JQR', 'HDMI'])
print(str(output))
