from pathlib import Path
import re, json, sqlite3
from docx import Document
from docx.shared import Cm, Pt, RGBColor
from docx.enum.text import WD_ALIGN_PARAGRAPH
from docx.oxml import OxmlElement
from docx.oxml.ns import qn

ROOT = Path(r'D:/3.code/ai-test/BTFX')
OUT = Path(r'E:/4.专利/软著/步态信息采集系统')
OUT.mkdir(parents=True, exist_ok=True)
DEST = OUT / '数据库设计说明书—步态信息采集系统V1.0.0.1.docx'
DB = ROOT / 'BTFX/bin/Debug/net10.0-windows/Data/Database/BTFX.db'
con = sqlite3.connect(DB.resolve().as_uri() + '?mode=ro', uri=True)
assert con.execute('pragma user_version').fetchone()[0] == 8
names = ['Departments','Users','Patients','MeasurementRecords','GaitParameters','Reports','SystemSettings','AnalysisResults','KinematicSummaries','AnalysisCsvFiles','QualityControls']
titles = ['科室信息','用户信息','患者信息','测量记录','步态参数','报告记录','系统设置','分析结果','运动学汇总','分析CSV文件','质量控制']
purposes = ['保存科室名称、代码及联系信息，供用户归属关联使用。','保存登录账号、密码摘要、权限角色及所属科室。','保存患者身份、身体信息及就诊信息，支持查询、导入和导出。','保存一次测量的患者、操作者、输入视频、执行状态和阶段进度。','保存测量的步态数值及扩展JSON，兼容早期字段和现行算法字段。','保存报告编号、关联结果、报告配置及导出文件路径。','以键值对形式保存数据库内系统设置；不等同于程序全部本地配置。','保存算法任务结果、错误信息、输出目录及结果包信息。','保存关节和骨盆活动范围汇总及扩展原始JSON。','登记分析产生的CSV文件类型、路径及文件存在状态，不保存CSV逐帧内容。','保存有效帧比例及可获得的质量信息；不代表所有质量字段均有算法输出。']
meta = {}
for path in (ROOT/'BTFX/Models').rglob('*.cs'):
    source = path.read_text(encoding='utf-8-sig')
    table = re.search(r'\[SugarTable\("([^\"]+)"\)\]', source)
    if not table: continue
    fields = {}
    for block in source.split('/// <summary>')[1:]:
        if '/// </summary>' not in block: continue
        comment, rest = block.split('/// </summary>', 1)
        match = re.search(r'\[SugarColumn\(([^\]]*)\)\]\s*public\s+[^\s]+\s+(\w+)', rest)
        if not match or 'IsIgnore = true' in match[1]: continue
        alias = re.search(r'ColumnName\s*=\s*"([^\"]+)"', match[1])
        key = alias[1] if alias else match[2]
        text = ' '.join(s.strip().removeprefix('///').strip() for s in comment.splitlines()).strip()
        text = re.sub(r'<[^>]+>', '', text)
        fields[key] = text
    meta[table[1]] = fields
overrides = {
('Patients','HospitalNumber'):'就诊号；沿用历史字段名HospitalNumber。',
('Patients','Phone'):'手机号；当前界面必填，并用于患者导入匹配。',
('Users','Username'):'登录账号。',
('Users','Name'):'用户姓名。',
('Users','Role'):'角色编码；游客值为历史兼容，不提供游客登录。',
('Reports','Status'):'历史报告状态编码；当前列表不展示该状态列。',
('MeasurementRecords','IsGuestData'):'历史游客数据标记；当前版本已取消游客入口。',
('GaitParameters','StrideLengthLeft'):'历史左侧长度兼容字段；不作为现行平均步长字段。',
('GaitParameters','StrideLengthRight'):'历史右侧长度兼容字段；不作为现行平均步长字段。',
('GaitParameters','StepLengthLeft'):'历史左侧长度兼容字段；使用时按来源映射解释。',
('GaitParameters','StepLengthRight'):'历史右侧长度兼容字段；使用时按来源映射解释。',
('GaitParameters','Cadence'):'步频，单位step/min；优先采用完整周期推导结果。',
('QualityControls','MeanKeypointConfidence'):'平均关键点置信度；可空兼容字段，无可靠数据时不显示。',
('QualityControls','ValidFrameRatio'):'有效帧比例；百分比显示前按结果读取逻辑归一化。',
('AnalysisResults','SummaryFilePath'):'结果摘要JSON文件路径。',
}
schema = {}
for name in names:
    cols = list(con.execute(f'pragma table_info("{name}")'))
    assert cols, name
    assert all(c[1] in meta[name] for c in cols), (name,[c[1] for c in cols if c[1] not in meta[name]])
    assert set(meta[name]) == {c[1] for c in cols}, (name,'model/schema mismatch')
    schema[name] = {'columns':cols,'indexes':list(con.execute(f'pragma index_list("{name}")')),'foreign_keys':list(con.execute(f'pragma foreign_key_list("{name}")'))}
assert all(not t['foreign_keys'] for t in schema.values())
(ROOT/'tmp/database-design/schema.json').write_text(json.dumps(schema,ensure_ascii=False,indent=2),encoding='utf-8')

d = Document()
for border in list(d.styles.element.iter(qn('w:pBdr'))):
    border.getparent().remove(border)
s = d.sections[0]
s.page_width=Cm(21); s.page_height=Cm(29.7)
s.top_margin=Cm(2);s.bottom_margin=Cm(2);s.left_margin=Cm(2);s.right_margin=Cm(2)
s.header_distance=Cm(0.8);s.footer_distance=Cm(0.8)
for n in ['Normal','Title','Heading 1','Heading 2','Heading 3','Heading 4']:
    st=d.styles[n];st.font.name='宋体';st._element.get_or_add_rPr().rFonts.set(qn('w:eastAsia'),'宋体')
    st.font.size=Pt(10.5)
    st.paragraph_format.space_after=Pt(6)
    st.paragraph_format.line_spacing=1.15
for n,size in [('Heading 1',16),('Heading 2',13),('Heading 3',12),('Heading 4',11)]:
    d.styles[n].font.size=Pt(size);d.styles[n].font.color.rgb=RGBColor.from_string('0075C4')
    d.styles[n].font.italic=False
    d.styles[n].paragraph_format.keep_with_next=True
d.styles['Title'].font.size=Pt(26);d.styles['Title'].font.color.rgb=RGBColor(0,0,0)
s.different_first_page_header_footer=True
s.header.paragraphs[0].text='步态信息采集系统  |  数据库设计说明书  |  V1.0.0.1'
s.header.paragraphs[0].runs[0].font.size=Pt(9)
f=s.footer.paragraphs[0]; f.alignment=WD_ALIGN_PARAGRAPH.RIGHT
f.add_run('BTFX.db    ')
field=OxmlElement('w:fldSimple');field.set(qn('w:instr'),'PAGE');f._p.append(field)
def para(text): return d.add_paragraph(text)
def heading(text,level=1): return d.add_heading(text,level)
def table(headers,rows,widths):
    t=d.add_table(rows=1, cols=len(headers));t.autofit=False
    for col,width in zip(t.columns,widths): col.width=Cm(width)
    for i,h in enumerate(headers): t.rows[0].cells[i].text=h
    for row in rows:
        for c,v in zip(t.add_row().cells,row): c.text=str(v)
    for ri,row in enumerate(t.rows):
        keep=OxmlElement('w:cantSplit');row._tr.get_or_add_trPr().append(keep)
        for i,c in enumerate(row.cells):
            c.width=Cm(widths[i]);tc=c._tc.get_or_add_tcPr()
            borders=OxmlElement('w:tcBorders')
            for edge in ['top','left','bottom','right']:
                el=OxmlElement('w:'+edge);el.set(qn('w:val'),'single');el.set(qn('w:sz'),'4');el.set(qn('w:color'),'7CBCE8');borders.append(el)
            tc.append(borders)
            if ri==0:
                sh=OxmlElement('w:shd');sh.set(qn('w:fill'),'D5EAF9');tc.append(sh)
            for p in c.paragraphs:
                p.paragraph_format.space_before=Pt(3);p.paragraph_format.space_after=Pt(3)
                p.paragraph_format.line_spacing=1.05
                for r in p.runs:r.font.size=Pt(9);r.bold=ri==0
    repeat=OxmlElement('w:tblHeader');t.rows[0]._tr.get_or_add_trPr().append(repeat)
    return t

for _ in range(4):para('')
p=d.add_paragraph('步态信息采集系统',style='Title');p.alignment=WD_ALIGN_PARAGRAPH.CENTER
p=d.add_paragraph('数据库设计说明书',style='Title');p.alignment=WD_ALIGN_PARAGRAPH.CENTER
para('')
for text in ['软件版本  V1.0.0.1','数据库  BTFX.db','数据库引擎  SQLite 3.50.4','数据库结构版本  8','编制单位  河南翔宇医疗设备股份有限公司','编制日期  2026年9月9日']:
    p=para(text);p.alignment=WD_ALIGN_PARAGRAPH.CENTER
d.add_page_break()
p=para('目录');p.runs[0].font.size=Pt(16);p.runs[0].bold=True
toc=OxmlElement('w:fldSimple');toc.set(qn('w:instr'),'TOC \\o "1-4" \\h \\z \\u');d.add_paragraph()._p.append(toc)
d.add_page_break();heading('1 引言')
para('本文说明步态信息采集系统V1.0.0.1的数据库组成、字段定义、索引及关联关系，用于软件著作权资料整理和数据库维护。内容依据当前实体映射、建表与升级代码，以及结构版本为8的本地数据库核对编制。本文不包含真实患者、用户账号或测量业务数据。')
para('参考资料采用“引言—数据库环境—数据库—表—字段”的数据字典结构。本系统使用本地SQLite数据库，不设置独立MariaDB或SQL Server服务器，故相应环境描述按本项目实际情况调整。')
heading('1.1 编写范围',2)
para('包括11张业务表及显式索引。SQLite内部维护的sqlite_sequence等对象不作为业务表。标记为IsIgnore的导航属性、界面显示值和运行时计算值不列入持久化字段。')
heading('1.2 约定与说明',2)
para('“非空”反映数据库结构的NOT NULL或主键约束，不代表界面所有必填规则；“主键、自增”指INTEGER PRIMARY KEY AUTOINCREMENT。表内类型按已核对数据库的声明记录，历史升级添加的TEXT列可能与新建库的varchar声明不同，但业务含义相同。')
para('SQLite采用类型亲和性；varchar(n)中的n不等于数据库自动限制输入长度，输入长度由应用层校验。布尔字段使用0/1，枚举使用数值编码。C#属性初始化值不等于SQL DEFAULT，本文不将二者混写。')
para('数据库中保留的历史兼容列可能不再显示于当前界面；保留列不代表该功能仍对用户开放。缺失参数允许为NULL，不应将缺失值直接解释为零。')
d.add_page_break();heading('2 数据库运行环境')
para('运行方式：Windows上位机本地文件数据库；无需独立数据库服务器。数据库引擎版本：SQLite 3.50.4。数据访问：SqlSugar及SQLite驱动。数据库结构版本通过PRAGMA user_version管理，当前目标值为8。')
heading('2.1 数据库 BTFX.db',2)
para('默认路径为程序目录下Data/Database/BTFX.db。数据库保存患者、测量、分析摘要与文件索引；原始视频、标注视频、逐帧CSV、结果JSON和导出文档位于本地文件目录，不直接作为视频二进制存入数据库。')
table(['序号','数据表','用途'],[[i+1,n,titles[i]] for i,n in enumerate(names)],[1.2,6.8,9])
d.add_page_break();heading('2.1.1 表',3)
for i,name in enumerate(names):
    if i and i not in [1,6,9,10]:d.add_page_break()
    heading(f'2.1.1.{i+1} 表 {name}',4)
    para(titles[i]+'。'+purposes[i])
    rows=[]
    for cid,col,typ,notnull,default,pk in schema[name]['columns']:
        desc=overrides.get((name,col),meta[name][col])
        if pk:desc=('主键，自增。' if name!='SystemSettings' else '主键。')+desc
        if default is not None:desc+=' SQL默认值：'+str(default)+'。'
        rows.append([cid+1,col,typ,'是' if notnull or pk else '否',desc])
    table(['位置','名称','类型','非空','说明'],rows,[1.1,4.6,2.6,1.1,7.6])
    if name=='GaitParameters':para('现行平均步长、平均步幅和步速分别使用StepLengthM、StrideLengthM和GaitSpeedMPerS，单位为m、m和m/s；旧长度列仅用于兼容，不依据其英文名直接推断现行步长或步幅。')
    if name=='Reports':para('MeasurementId具有唯一索引，每次测量最多对应一条报告记录。报告内容由关联分析结果与报告配置生成；报告记录存在不代表PDF或Word文件已经导出。')
    if name=='AnalysisCsvFiles':para('FileType的bigint(50)为当前库的实际声明，应用层按CsvFileType枚举处理，不表示50字节文件类型文本。FileExists为记录值，访问时仍需检查文件当前是否存在。')

heading('3 表间关联与完整性').paragraph_format.page_break_before=True
para('以下为应用层逻辑关联。已核对数据库未声明FOREIGN KEY约束，因此不能描述为数据库自动级联删除；关联校验和相关记录清理由业务服务执行。除报告的测量关联外，下表不暗示唯一性。')
rels=[('Users.DepartmentId','Departments.Id','用户所属科室，可空'),('Patients.CreatedBy','Users.Id','患者信息创建者'),('MeasurementRecords.PatientId','Patients.Id','测量归属患者'),('MeasurementRecords.UserId','Users.Id','测量操作者'),('GaitParameters.MeasurementId','MeasurementRecords.Id','步态参数所属测量'),('GaitParameters.AnalysisResultId','AnalysisResults.Id','参数对应分析结果，可空'),('AnalysisResults.MeasurementId','MeasurementRecords.Id','分析任务所属测量'),('KinematicSummaries.AnalysisResultId','AnalysisResults.Id','运动学汇总所属结果'),('AnalysisCsvFiles.AnalysisResultId','AnalysisResults.Id','CSV文件所属结果'),('QualityControls.AnalysisResultId','AnalysisResults.Id','质量信息所属结果'),('Reports.MeasurementId','MeasurementRecords.Id','同一测量最多一条报告'),('Reports.AnalysisResultId','AnalysisResults.Id','关联分析结果，可空'),('Reports.PatientId','Patients.Id','报告归属患者'),('Reports.UserId','Users.Id','报告创建者')]
table(['关联字段','目标字段','关系说明'],rels,[7,5,5])
para('删除患者采用逻辑删除，更新Patients.Status。删除测量时，在事务中清理关联报告、分析子表、步态参数、分析结果及测量记录；关联本地分析目录由文件清理流程单独处理，文件系统与数据库不是同一事务。')
heading('3.1 数据库对象说明',2)
para('当前业务结构未定义视图、触发器或存储过程。系统设置表以Key为主键，其主键索引由SQLite维护；整数主键的内部管理不另列为显式业务索引。')
d.add_page_break();heading('4 索引设计')
indexes=[]
for name in names:
    for seq,idx,unique,origin,partial in schema[name]['indexes']:
        if idx.startswith('sqlite_'):continue
        columns=','.join(r[2] for r in con.execute(f'pragma index_info("{idx}")'))
        indexes.append([name,idx,columns,'是' if unique else '否'])
table(['数据表','索引名称','字段','唯一'],indexes,[4,7.8,4,1.2])
para('用户名、手机号、报告编号等普通索引主要用于查询加速，不等于数据库唯一约束。患者手机号的导入匹配属于应用层逻辑。UX_Reports_MeasurementId用于约束同一测量只有一条报告记录。')
d.add_page_break();heading('5 状态编码与存储边界')
table(['字段或类型','编码说明'],[
('Users.Role','0 管理员；1 操作员；2 游客（历史兼容）。'),('Patients.Gender','0 男；1 女。'),('Patients.Status','0 正常；1 已删除。'),('MeasurementRecords.Status','0 待处理；1 分析中；2 已完成；3 已取消；4 分析失败。'),('MeasurementRecords.MeasurementType','0 自然步行；1 快走；2 慢走；3 其他。'),('MeasurementRecords.VideoImportMode','0 本地导入；1 实时采集。该字段不是单/双视角标志。'),('Reports.Status','0 Draft；1 Completed；2 Printed；3 Outdated。保留历史编码，当前列表不使用该列作为独立业务操作状态。'),('AnalysisCsvFiles.FileType','0 关节角度；1 关键点轨迹；2 关键点速度；3 关节角速度。'),('布尔字段','0 否；1 是。')],[6,11])
heading('5.1 数据库与外部文件',2)
para('单/双视角显示结合视频输入、测量配置和结果内容确定，不将VideoImportMode误写为分析模式。详细关节曲线、周期和轨迹数据通过关联结果文件读取；数据库保存摘要、JSON扩展和文件路径。')
para('Data/Config/appsettings.json保存应用配置；软件激活资料、4G本地授权状态及相机配置由各自文件与服务管理，不新增为本文11张业务表。公司单位名称及图标等不能全部归入SystemSettings表。')
heading('5.2 版本维护与数据保护',2)
para('数据库启动时检查结构版本。新库建表并初始化必要设置；旧库按版本升级。版本8整理同测量的重复报告，并建立报告测量唯一索引。初始化异常时保留恢复副本并报告错误，不应直接把异常旧库当作空库覆盖。')
para('用户密码保存为摘要与盐值，不在本文列出具体账号密码。数据库备份与结果文件备份应区分：仅有数据库文件不能恢复已删除的视频、CSV或结果包。进行资料交接时应同时保留需要的分析成果文件。')
para('结构核对依据：Models实体映射、Data/DatabaseInitializer.cs建表与升级代码、Data/DatabaseFactory.cs路径定义，以及结构版本8数据库的只读表结构和索引信息。')
d.save(DEST)
con.close()
print(str(DEST).encode('ascii','backslashreplace').decode())
