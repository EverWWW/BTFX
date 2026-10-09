from pathlib import Path
from zipfile import ZipFile, ZIP_DEFLATED
from copy import deepcopy
from lxml import etree as E
import hashlib

BASE = Path(__file__).resolve().parent
OUT = Path('D:/3.code/ai-test/BTFX/output/招标及挂网参数_20260922')
OUT.mkdir(parents=True, exist_ok=True)
NS = {'w': 'http://schemas.openxmlformats.org/wordprocessingml/2006/main'}
def tag(s): return '{'+NS['w']+'}'+s

# The only changed package part is the main document body.
def make(source, filename, rows, title_index, heading_index, body_index):
    with ZipFile(BASE/source) as z:
        parts = {n:z.read(n) for n in z.namelist()}
    root = E.fromstring(parts['word/document.xml'])
    body=root.find('w:body',NS)
    ps=body.findall('w:p',NS)
    patterns={'title':deepcopy(ps[title_index]), 'heading':deepcopy(ps[heading_index]), 'body':deepcopy(ps[body_index])}
    for child in list(body):
        if child.tag != tag('sectPr'): body.remove(child)
    for role,text in rows:
        p=deepcopy(patterns[role])
        for key in list(p.attrib): del p.attrib[key]
        for child in list(p):
            if child.tag!=tag('pPr'):p.remove(child)
        pr=p.find('w:pPr',NS)
        if pr is None:pr=E.SubElement(p,tag('pPr'))
        for name in ['numPr','pageBreakBefore','keepNext','keepLines','ind','spacing','pStyle']:
            for c in pr.findall('w:'+name,NS):pr.remove(c)
        spacing=E.SubElement(pr,tag('spacing'))
        spacing.set(tag('line'),'360' if source=='source-2.docx' else '280')
        spacing.set(tag('lineRule'),'auto')
        spacing.set(tag('after'),'80' if role=='body' else '120')
        E.SubElement(pr,tag('keepLines'))
        if role in ('title','heading'):
            E.SubElement(pr,tag('keepNext'))
        if role=='title':
            E.SubElement(pr,tag('pStyle')).set(tag('val'),'Title')
        r=E.SubElement(p,tag('r')); rp=E.SubElement(r,tag('rPr'))
        fonts=E.SubElement(rp,tag('rFonts'))
        for key in ['ascii','hAnsi','eastAsia']:fonts.set(tag(key),'宋体')
        E.SubElement(rp,tag('sz')).set(tag('val'),'30' if role!='body' else '24')
        E.SubElement(rp,tag('color')).set(tag('val'),'000000')
        if role!='body' or text.startswith('▲'):E.SubElement(rp,tag('b'))
        E.SubElement(r,tag('t')).text=text
        body.insert(len(body)-1,p)
    parts['word/document.xml']=E.tostring(root,xml_declaration=True,encoding='UTF-8',standalone=True)
    path=OUT/filename
    with ZipFile(path,'w',ZIP_DEFLATED) as z:
        for n,v in parts.items():z.writestr(n,v)
    with ZipFile(BASE/source) as a, ZipFile(path) as b:
        assert a.namelist()==b.namelist()
        assert all(a.read(n)==b.read(n) for n in a.namelist() if n!='word/document.xml')
    print(path)

web=[
('title','步态信息采集系统 XY-K-BTFX-I'),
('heading','挂网参数'),
('body','标注说明：▲为本设备重点优势项，不表示独家功能或强制采购条件。'),
('body','1、功能用途：用于对神经系统和骨骼运动系统的病变或损伤影响行走功能的患者进行步态评估。'),
('body','2、工作原理：通过摄像机非接触式采集行走视频，利用人体关键点识别和运动分析算法提取步态参数，提供参数、曲线、标注视频和报告。'),
('body','▲3、分析模式：支持侧面单视角及侧面、正面双视角分析，支持现场视频采集和本地视频导入；不同模式按实际有效数据展示相应参数。'),
('body','4、测量流程：支持新建测量、视频校验、回放检查、启动及停止分析、分析进度和用时显示、结果查看；视频不可读或不符合条件时提供提示。'),
('body','5、视频采集：支持相机连接状态显示、相机编号配置、实时预览、录制时长选择、方向旋转及翻转、录制倒计时和录制后回放。'),
('body','▲6、双相机触发：配备适配的同步触发器时，支持对侧面和正面相机进行外部硬件触发采集；未配同步器时可采用已适配的双相机采集方式。'),
('body','▲7、时空参数：支持显示步态周期、平均步长、平均步幅、平均步频、平均步速，以及站立相、摆动相、单支撑和双支撑时间等参数。'),
('body','8、运动学及左右侧参数：支持左右髋、膝、踝关节角度及活动范围（ROM）、左右步幅、站立相和摆动相时间及占比、左右步幅差及差值百分比；双视角有效数据支持躯干和骨盆角度显示。'),
('body','▲9、视频与曲线联动：支持单路标注视频或侧面、正面标注视频拼接预览；播放、暂停及拖动进度时，角度曲线中的时间指示线同步移动。分析详情视频支持0.1～10倍速选择。'),
('body','10、患者及记录管理：支持患者新增、编辑、删除、查询、导入和导出；支持按患者姓名和测量日期查询历史测量记录、查看结果和删除记录。'),
('body','▲11、结果包管理：支持单条、批量导出软件可读的完整分析结果包，并支持重新导入后查看参数、曲线和已包含的标注视频；导入导出显示进度。结果包不包含原始采集视频。'),
('body','▲12、报告功能：支持报告摘要、预览、PDF导出和打印；可选择时空参数、运动学参数、躯干和骨盆参数、对称性分析、左右侧参数及曲线图；支持单位名称和图标显示。'),
('body','13、系统维护：支持账号登录、用户及科室管理、备份管理、视频文件存储空间查看、目录打开和设备配置；支持中文、英文界面切换。'),
('body','14、计算机配置：14代Intel Core i3或以上，内存≥8GB，硬盘≥200GB，USB3.0接口，RTX3050及以上显卡，Windows10或以上操作系统。'),
('body','15、采集规格：大恒相机方案支持2048×1536、1920×1080、1280×960分辨率及30、60、90fps档位，实际可选组合由交付配置限定。受限配置下，高帧率仅可选择1920×1080及以下分辨率，2048×1536可选30或60fps。'),
('body','16、三脚架：连接相机后的成像中心高度可在600～1200mm范围内连续或分档调节并稳定锁定；实际高度与设定值偏差不超过±50mm。'),
('body','说明：同步触发器是否随设备供货以合同及装箱单为准；采集规格应按交付电脑、相机和接口组合验证，不承诺最低计算机配置下全部最高参数可同时使用。')]

tender=[
('title','步态信息采集系统 XY-K-BTFX-I'),
('heading','工作原理'),
('body','本系统采用非接触式视频采集方式，通过侧面或侧面、正面摄像机记录人体行走过程，利用人体关键点识别和运动分析算法，提取步态时空参数、关节角度及相关运动学信息，用于步态评估。'),
('body','系统提供视频采集或导入、回放检查、分析处理、结果复核及报告输出流程。分析后的标注视频与角度曲线可按时间联动查看，便于复核测量结果。'),
('heading','技术参数'),
('body','标注说明：▲为重点优势项，不代表独家功能或强制采购条件。'),
('body','1、硬件配置'),
('body','1.1、计算机'),
('body','1.1.1 CPU：14代Intel Core i3或以上。'),
('body','1.1.2 内存：8GB或以上；硬盘：200GB或以上。'),
('body','1.1.3 接口：USB3.0；显卡：RTX3050及以上。'),
('body','1.1.4 操作系统：Windows10或以上。计算机配置可根据采集和分析需求提高。'),
('body','1.2、摄像机及采集'),
('body','1.2.1 支持侧面单相机及侧面、正面双相机采集，提供连接状态显示及相机编号配置。'),
('body','1.2.2 大恒相机方案支持2048×1536、1920×1080、1280×960分辨率，支持30、60、90fps档位。实际可选组合按交付配置确定。'),
('body','1.2.3 受限配置下，高帧率与2048×1536分辨率互斥；高帧率可选择1920×1080及以下分辨率，2048×1536可选择30或60fps。最低计算机配置不作为全部最高参数同时可用的承诺。'),
('body','▲1.2.4 配备适配的同步触发器时，支持侧面和正面相机外部硬件触发采集；同时保留不使用同步触发器的适配采集方式。同步器是否随设备供货以合同和装箱单为准。'),
('body','1.2.5 支持录制前实时预览、录制倒计时、录制时长选择、横向或纵向设置、画面翻转和录制后回放。相机成像参数通过适配的厂家配置软件设置。'),
('body','1.3、三脚架'),
('body','连接相机后的成像中心高度可在600～1200mm范围内连续或分档调节，并可稳定锁定；在该范围内实际高度与设定值偏差不超过±50mm。'),
('body','2、软件功能'),
('body','2.1、测量评估'),
('body','▲2.1.1 支持侧面单视角与侧面、正面双视角分析，可导入本地视频或直接采集视频；双视角模式可补充躯干及骨盆相关信息，单视角模式不展示缺少依据的对应参数。'),
('body','2.1.2 支持新建测量、填写测量名称、类型及备注，检查视频可读性、帧率、分辨率、时长等信息，并对不满足分析要求的视频提示。'),
('body','2.1.3 支持分析前回放检查、启动分析、停止分析、分析阶段及进度显示；分析完成后查看结果，重新分析需重新导入或采集视频。'),
('body','▲2.1.4 时空参数包括步态周期、平均步长、平均步幅、平均步频、平均步速、站立相时间、摆动相时间、双支撑时间和单支撑时间。'),
('body','2.1.5 运动学参数包括左右髋、膝、踝关节角度及活动范围（ROM）；双视角且数据有效时提供躯干倾斜和骨盆角度相关参数。'),
('body','2.1.6 支持左右步幅、左右站立相和摆动相时间及占比、左右步幅差和差值百分比等左右侧及对称性指标，以及步态周期明细。缺失或无效数据不以零值冒充测量结果。'),
('body','2.2、数据库及记录管理'),
('body','2.2.1 支持患者信息新增、编辑、删除、查询、导入和导出；支持按患者姓名和日期范围筛选测量记录。'),
('body','2.2.2 支持历史测量结果查看、记录删除，以及待处理或失败任务继续处理；无有效分析结果时不提供结果导出。'),
('body','▲2.2.3 支持单条及批量导出软件可读的完整分析结果包，重新导入后可查看参数、曲线和包内标注视频，导入导出提供进度提示。结果包不包含原始采集视频，不代替原始视频备份。'),
('body','2.3、查看视图'),
('body','2.3.1 分析详情分为总体情况、参数显示和视频预览三个页面，分别展示概要、详细指标和可视化回放。'),
('body','▲2.3.2 双视角侧面和正面标注视频拼接显示，单视角显示单路视频；播放、暂停及拖动进度时，多个角度曲线中的当前时间指示线同步移动。'),
('body','2.3.3 分析详情视频支持0.1～10倍速选择；支持查看左右髋、膝、踝角度曲线，双视角有效数据支持骨盆和躯干曲线分别展示。预览生成期间提供状态及进度提示。'),
('body','2.4、测量报告'),
('body','▲2.4.1 支持报告摘要、报告预览及内容选择，可按需要展示步态时空参数、运动学参数、躯干和骨盆参数、对称性分析、左右侧参数和曲线图。'),
('body','2.4.2 支持与预览内容对应的PDF导出及系统打印；支持单位名称、图标、患者及测量信息显示。'),
('body','2.5、系统设置'),
('body','2.5.1 支持账号登录、记住密码、用户和科室管理、单位信息设置、设备配置及中英文界面切换。'),
('body','2.5.2 支持自动及手动备份、备份历史查看、录制视频和分析结果目录空间占用显示与刷新、打开对应目录及日志信息查看。'),
('heading','适用范围'),
('body','用于对神经系统和骨骼运动系统的病变或损伤影响行走功能的患者进行步态评估。')]
make('source-2.docx','步态信息采集系统XY-K-BTFX-I_挂网参数_优势标注版.docx',web,0,2,3)
make('source-3.docx','步态信息采集系统XY-K-BTFX-I_招标技术参数_优势标注版.docx',tender,0,1,10)
