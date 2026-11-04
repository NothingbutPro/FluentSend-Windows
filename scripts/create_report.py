"""Render the checked-in Markdown report as a local PDF. Requires reportlab."""
from __future__ import annotations

import html
from pathlib import Path
import re

from reportlab.lib import colors
from reportlab.lib.enums import TA_LEFT
from reportlab.lib.pagesizes import A4
from reportlab.lib.styles import ParagraphStyle, getSampleStyleSheet
from reportlab.pdfbase import pdfmetrics
from reportlab.pdfbase.ttfonts import TTFont
from reportlab.platypus import (
    Image, PageBreak, Paragraph, Preformatted, SimpleDocTemplate, Spacer,
    Table, TableStyle,
)

ROOT = Path(__file__).resolve().parents[1]
SOURCE = ROOT / "docs/FluentSend_Windows_Implementation_Report.md"
OUTPUT = ROOT / "output/pdf/FluentSend_Windows_Implementation_Report.pdf"
FONTS = Path("C:/Windows/Fonts")
for name, file in (("Body", "segoeui.ttf"), ("Strong", "seguisb.ttf"), ("Code", "consola.ttf")):
    pdfmetrics.registerFont(TTFont(name, str(FONTS / file)))
pdfmetrics.registerFontFamily("Body", normal="Body", bold="Strong", italic="Body", boldItalic="Strong")

NAVY = colors.HexColor("#071329")
INDIGO = colors.HexColor("#5D61FF")
MUTED = colors.HexColor("#53617D")
STROKE = colors.HexColor("#DCE2EF")
PAGE_W, PAGE_H = A4
WIDTH = PAGE_W - 100
styles = getSampleStyleSheet()
styles.add(ParagraphStyle("ReportTitle", fontName="Strong", fontSize=28, leading=34, textColor=NAVY, spaceAfter=12))
styles.add(ParagraphStyle("ReportHeading", fontName="Strong", fontSize=17, leading=22, textColor=NAVY, spaceBefore=5, spaceAfter=12, keepWithNext=True))
styles.add(ParagraphStyle("ReportSubheading", fontName="Strong", fontSize=10.8, leading=15, textColor=INDIGO, spaceBefore=10, spaceAfter=7, keepWithNext=True))
styles.add(ParagraphStyle("ReportBody", fontName="Body", fontSize=9.25, leading=13.7, textColor=NAVY, spaceAfter=8, alignment=TA_LEFT))
styles.add(ParagraphStyle("ReportBullet", parent=styles["ReportBody"], leftIndent=10, firstLineIndent=0, bulletIndent=0, spaceAfter=5))
styles.add(ParagraphStyle("ReportCell", parent=styles["ReportBody"], fontSize=8.5, leading=12, spaceAfter=0, wordWrap="CJK"))
styles.add(ParagraphStyle("ReportTableHeader", parent=styles["ReportCell"], fontName="Strong", textColor=colors.white))
styles.add(ParagraphStyle("ReportCode", fontName="Code", fontSize=8, leading=12, textColor=NAVY, backColor=colors.HexColor("#F1F4FA"), borderPadding=9, spaceBefore=6, spaceAfter=10))


def inline(value: str) -> str:
    value = html.escape(value)
    value = re.sub(r"\*\*(.+?)\*\*", r"<b>\1</b>", value)
    value = re.sub(r"`(.+?)`", r'<font name="Code">\1</font>', value)
    return value


def furniture(canvas, document):
    canvas.saveState()
    canvas.setFillColor(INDIGO)
    canvas.roundRect(50, PAGE_H - 37, 17, 17, 4, stroke=0, fill=1)
    canvas.setFillColor(colors.white)
    canvas.setFont("Strong", 12)
    canvas.drawString(54.5, PAGE_H - 33.5, "F")
    canvas.setFillColor(NAVY)
    canvas.setFont("Strong", 9)
    canvas.drawString(74, PAGE_H - 31, "FluentSend")
    canvas.setFont("Body", 8)
    canvas.setFillColor(MUTED)
    canvas.drawRightString(PAGE_W - 50, PAGE_H - 31, "WINDOWS / NATIVE MVP")
    canvas.setStrokeColor(STROKE)
    canvas.line(50, 40, PAGE_W - 50, 40)
    canvas.setFont("Body", 7.5)
    canvas.drawString(50, 25, "4 November 2026  |  Local development handoff")
    canvas.drawRightString(PAGE_W - 50, 25, f"{document.page}")
    canvas.restoreState()


def render():
    OUTPUT.parent.mkdir(parents=True, exist_ok=True)
    document = SimpleDocTemplate(str(OUTPUT), pagesize=A4, rightMargin=50, leftMargin=50,
        topMargin=58, bottomMargin=54, title="FluentSend Windows - Native MVP Implementation Report",
        author="FluentSend", subject="Native Windows foundation, full branding update and verification")
    story = []
    lines = SOURCE.read_text(encoding="utf-8").splitlines()
    i = 0
    while i < len(lines):
        line = lines[i].strip()
        i += 1
        if not line:
            continue
        if line == "<!-- pagebreak -->":
            story.append(PageBreak())
        elif line.startswith("```"):
            code = []
            while i < len(lines) and not lines[i].startswith("```"):
                code.append(lines[i])
                i += 1
            i += 1
            story.append(Preformatted("\n".join(code), styles["ReportCode"]))
        elif line.startswith("|"):
            rows = [line]
            while i < len(lines) and lines[i].strip().startswith("|"):
                rows.append(lines[i].strip())
                i += 1
            data = []
            for row_index, row in enumerate(rows):
                if re.fullmatch(r"[|:\-\s]+", row):
                    continue
                cells = [cell.strip() for cell in row.strip("|").split("|")]
                style = styles["ReportTableHeader"] if row_index == 0 else styles["ReportCell"]
                data.append([Paragraph(inline(cell), style) for cell in cells])
            table = Table(data, colWidths=[150, WIDTH - 150], hAlign="LEFT", repeatRows=1)
            table.setStyle(TableStyle([
                ("BACKGROUND", (0, 0), (-1, 0), NAVY),
                ("ROWBACKGROUNDS", (0, 1), (-1, -1), [colors.HexColor("#F1F4FA"), colors.white]),
                ("VALIGN", (0, 0), (-1, -1), "TOP"),
                ("LEFTPADDING", (0, 0), (-1, -1), 9), ("RIGHTPADDING", (0, 0), (-1, -1), 9),
                ("TOPPADDING", (0, 0), (-1, -1), 7), ("BOTTOMPADDING", (0, 0), (-1, -1), 7),
                ("LINEBELOW", (0, -1), (-1, -1), 0.5, STROKE),
            ]))
            story.extend([table, Spacer(1, 9)])
        elif line.startswith("!["):
            match = re.fullmatch(r"!\[(.*?)\]\((.*?)\)", line)
            if not match:
                raise ValueError("Invalid report image")
            path = (SOURCE.parent / match.group(2)).resolve()
            picture = Image(str(path))
            picture.drawHeight *= WIDTH / picture.drawWidth
            picture.drawWidth = WIDTH
            story.extend([Spacer(1, 6), picture, Spacer(1, 9)])
        elif line.startswith("### "):
            story.append(Paragraph(inline(line[4:]), styles["ReportSubheading"]))
        elif line.startswith("## "):
            story.append(Paragraph(inline(line[3:]), styles["ReportHeading"]))
        elif line.startswith("# "):
            story.append(Paragraph(inline(line[2:]), styles["ReportTitle"]))
        elif line.startswith("- "):
            story.append(Paragraph(inline(line[2:]), styles["ReportBullet"], bulletText="-"))
        else:
            story.append(Paragraph(inline(line), styles["ReportBody"]))
    document.build(story, onFirstPage=furniture, onLaterPages=furniture)
    print(OUTPUT)


if __name__ == "__main__":
    render()
