import { read, utils, type WorkSheet } from "xlsx";

export type ExcelCell = { text: string; colSpan: number; rowSpan: number };
export type ExcelSheet = {
  name: string;
  rows: ExcelCell[][];
  isCut: boolean;
};

const MAX_ROWS = 2000;
const MAX_COLUMNS = 100;
const MAX_CELLS = 200_000;

let cellsLeft = MAX_CELLS;

function readSheet(name: string, sheet: WorkSheet): ExcelSheet {
  const result: ExcelSheet = { name, rows: [], isCut: false };
  if (!sheet["!ref"]) return result;

  const fullRange = utils.decode_range(sheet["!fullref"] ?? sheet["!ref"]);
  const { s: start, e: end } = utils.decode_range(sheet["!ref"]);
  const lastRow = Math.min(end.r, start.r + MAX_ROWS - 1);
  const lastColumn = Math.min(end.c, start.c + MAX_COLUMNS - 1);
  result.isCut = lastRow < fullRange.e.r || lastColumn < fullRange.e.c;

  const spans = new Map<string, { colSpan: number; rowSpan: number }>();
  const covered = new Set<string>();
  for (const { s, e } of sheet["!merges"] ?? []) {
    const mergedRow = Math.min(e.r, lastRow);
    const mergedColumn = Math.min(e.c, lastColumn);
    for (let r = s.r; r <= mergedRow; r++) {
      for (let c = s.c; c <= mergedColumn; c++) covered.add(`${r},${c}`);
    }
    covered.delete(`${s.r},${s.c}`);
    spans.set(`${s.r},${s.c}`, {
      colSpan: mergedColumn - s.c + 1,
      rowSpan: mergedRow - s.r + 1,
    });
  }

  for (let r = start.r; r <= lastRow; r++) {
    cellsLeft -= lastColumn - start.c + 1;
    if (cellsLeft < 0) {
      result.isCut = true;
      break;
    }

    const row: ExcelCell[] = [];
    for (let c = start.c; c <= lastColumn; c++) {
      const key = `${r},${c}`;
      if (covered.has(key)) continue;

      const cell = sheet[utils.encode_cell({ r, c })];
      const span = spans.get(key) ?? { colSpan: 1, rowSpan: 1 };
      row.push({ text: cell ? utils.format_cell(cell) : "", ...span });
    }
    result.rows.push(row);
  }

  return result;
}

self.onmessage = (event: MessageEvent<ArrayBuffer>) => {
  const workbook = read(event.data, {
    type: "array",
    sheetRows: MAX_ROWS,
    cellFormula: false,
    cellHTML: false,
  });

  const sheets: ExcelSheet[] = [];
  for (const name of workbook.SheetNames) {
    const sheet = workbook.Sheets[name];
    if (sheet) sheets.push(readSheet(name, sheet));
  }
  self.postMessage(sheets);
};
