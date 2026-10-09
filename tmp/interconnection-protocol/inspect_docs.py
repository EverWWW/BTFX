from pathlib import Path
from docx import Document


def iter_block_items(document):
    body = document.element.body
    for child in body.iterchildren():
        if child.tag.endswith("}p"):
            texts = [node.text or "" for node in child.iter() if node.tag.endswith("}t")]
            text = "".join(texts).strip()
            if text:
                yield f"P|{text}"
        elif child.tag.endswith("}tbl"):
            rows = []
            for row in child.iterchildren():
                if not row.tag.endswith("}tr"):
                    continue
                cells = []
                for cell in row.iterchildren():
                    if not cell.tag.endswith("}tc"):
                        continue
                    texts = [node.text or "" for node in cell.iter() if node.tag.endswith("}t")]
                    cells.append("".join(texts).strip().replace("\n", " / "))
                rows.append(" || ".join(cells))
            yield "T|" + "\n  ".join(rows)


for path in map(Path, __import__("sys").argv[1:]):
    document = Document(path)
    print(f"===== {path.name} =====")
    print(f"sections={len(document.sections)} tables={len(document.tables)} paragraphs={len(document.paragraphs)}")
    for index, block in enumerate(iter_block_items(document), 1):
        print(f"{index:03d} {block}")
