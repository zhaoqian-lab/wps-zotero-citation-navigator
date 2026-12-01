"use strict";

const zoteroNavigationFields = {
  citation: /^\s*ADDIN\s+ZOTERO_ITEM\s+CSL_CITATION\b/i,
  bibliography: /^\s*ADDIN\s+ZOTERO_BIBL\b/i,
};
const zoteroChoiceKey = "citation-Navigation-choice";
const zoteroReturnKey = "citation-Navigation-return-";
const zoteroBibliographyCatalogs = new Map();
let zoteroGestureMailbox = null;
let lastZoteroGesture = null;
let zoteroGestureStartedAt = 0;
let zoteroGestureReadPending = false;

function citationNumbers(text) {
  const contents = String(text).match(/^\s*[\[［]([\s\S]+)[\]］]\s*$/);
  if (!contents) return null;

  const visible = [];
  const options = new Set();
  const expression = /\s*([1-9]\d{0,5})(?:\s*[-‐‑‒–—−－~～]\s*([1-9]\d{0,5}))?\s*(?:[,，、;；]|$)/gy;
  const offset = contents.index + contents[0].indexOf(contents[1]);

  while (expression.lastIndex < contents[1].length) {
    const start = expression.lastIndex;
    const match = expression.exec(contents[1]);
    if (!match) return null;

    const first = Number(match[1]);
    const last = match[2] === undefined ? first : Number(match[2]);
    if (first > last || last - first > 500) return null;

    const firstIndex = offset + start + match[0].indexOf(match[1]);
    visible.push({ number: first, start: firstIndex, end: firstIndex + match[1].length });
    if (match[2] !== undefined) {
      const lastIndex = offset + start + match[0].lastIndexOf(match[2]);
      visible.push({ number: last, start: lastIndex, end: lastIndex + match[2].length });
    }
    for (let number = first; number <= last; number++) options.add(number);
    if (options.size > 500) return null;
  }

  if (/[,\uFF0C、;；]\s*$/.test(contents[1])) return null;
  return options.size ? { visible, options: Array.from(options) } : null;
}

function selectedNumber(citation, start, end) {
  if (citation.options.length === 1) return citation.options[0];
  const matches = citation.visible.filter(token =>
    start === end
      ? token.start <= start && start <= token.end
      : start < token.end && token.start < end
  );
  return matches.length === 1 ? matches[0].number : null;
}

function fieldMatches(field, expression) {
  try {
    return expression.test(String(field.Code.Text));
  } catch (_) {
    return false;
  }
}

function containingField(fields, current, expression) {
  for (let index = 1, count = fields.Count; index <= count; index++) {
    const field = fields.Item(index);
    if (!fieldMatches(field, expression)) continue;
    const result = field.Result;
    if (result.Start <= current.Start && current.End <= result.End) return field;
  }
  return null;
}

function citationAtSelection(doc, selection) {
  const current = selection.Range;
  const expression = zoteroNavigationFields.citation;
  // Some WPS releases omit the enclosing field from a collapsed selection.
  return containingField(selection.Fields, current, expression) ||
    containingField(current.Paragraphs.Item(1).Range.Fields, current, expression) ||
    containingField(doc.Fields, current, expression);
}

function bibliographyLabel(text) {
  const value = String(text);
  const match = value.match(/^\s*([\[［]\s*([1-9]\d{0,5})\s*[\]］])/) ||
    value.match(/^\s*(([1-9]\d{0,5})[.．、])(?:\s|$)/);
  if (!match) return null;
  return { number: Number(match[2]), text: match[1], offset: match[0].indexOf(match[1]) };
}

function bibliographyEntry(doc, source, paragraph) {
  const start = Math.max(paragraph.Start, source.start);
  const end = Math.min(paragraph.End, source.end);
  if (end <= start) return null;

  // In the first bibliography paragraph, WPS includes the hidden ADDIN code
  // in the paragraph offsets but omits it from the displayed paragraph text.
  const literal = bibliographyLabel(doc.Range(start, end).Text);
  if (literal) {
    const labelStart = start + literal.offset;
    return { number: literal.number, start, labelStart, labelEnd: labelStart + literal.text.length };
  }
  try {
    const listLabel = bibliographyLabel(paragraph.ListFormat.ListString);
    return listLabel && { number: listLabel.number, start, listLabel: listLabel.text };
  } catch (_) {
    return null;
  }
}

function bibliographySource(fields, slot) {
  const field = fields.Item(slot);
  if (!fieldMatches(field, zoteroNavigationFields.bibliography)) return null;
  const result = field.Result;
  return { slot, result, start: result.Start, end: result.End, text: String(result.Text) };
}

function bibliographyCatalog(doc) {
  const key = String(doc.DocID);
  const fields = doc.Fields;
  const count = fields.Count;
  const previous = zoteroBibliographyCatalogs.get(key);
  let live = previous && count === previous.fieldCount
    ? previous.sources.map(source => bibliographySource(fields, source.slot))
    : null;

  if (!live || live.some(source => !source)) {
    live = [];
    for (let index = 1; index <= count; index++) {
      const source = bibliographySource(fields, index);
      if (source) live.push(source);
    }
  } else if (!previous.hasListLabels && live.every((source, index) => {
    const stored = previous.sources[index];
    // Exact text comparison catches a Zotero refresh even when every offset
    // and the field count stay the same.
    return source.start === stored.start && source.end === stored.end && source.text === stored.text;
  })) {
    return previous;
  }

  const sources = [];
  const targets = new Map();
  let hasListLabels = false;
  for (const { result, ...source } of live) {
    sources.push(source);
    const paragraphs = result.Paragraphs;
    for (let index = 1, count = paragraphs.Count; index <= count; index++) {
      const entry = bibliographyEntry(doc, source, paragraphs.Item(index).Range);
      if (!entry) continue;
      hasListLabels ||= entry.listLabel !== undefined;
      const prior = targets.get(entry.number);
      targets.set(entry.number, prior === undefined || prior === entry.start ? entry.start : null);
    }
  }

  const catalog = { fieldCount: count, sources, targets, hasListLabels };
  if (sources.length) zoteroBibliographyCatalogs.set(key, catalog);
  else zoteroBibliographyCatalogs.delete(key);
  return catalog;
}

function invalidateBibliography(doc) {
  if (doc && doc.DocID !== undefined) zoteroBibliographyCatalogs.delete(String(doc.DocID));
  else zoteroBibliographyCatalogs.clear();
}

function showRange(doc, range) {
  range.Select();
  doc.ActiveWindow.ScrollIntoView(range, true);
}

function citationId(field) {
  const match = String(field.Code.Text).match(/"citationID"\s*:\s*"([^"]+)"/);
  return match ? match[1] : null;
}

function citationOrigin(field, position) {
  const result = field.Result;
  return {
    start: result.Start,
    offset: Math.max(0, Math.min(position - result.Start, result.End - result.Start)),
    id: citationId(field),
    text: String(result.Text)
  };
}

function jumpToReference(doc, number, origin) {
  const catalog = bibliographyCatalog(doc);
  if (!catalog.sources.length) {
    throw new Error("没有找到 Zotero 生成的参考书目。请先用 Zotero 插入参考书目。");
  }
  const target = catalog.targets.get(number);
  if (target === null) {
    throw new Error("找到多个编号为 [" + number + "] 的参考文献，请检查文末编号。");
  }
  if (target === undefined) {
    throw new Error("文末参考书目中没有找到编号 [" + number + "]。请检查编号或先刷新 Zotero。");
  }
  showRange(doc, doc.Range(target, target));
  Application.PluginStorage.setItem(zoteroReturnKey + doc.DocID, JSON.stringify({ origin, number }));
}

function lastCitation(doc) {
  return JSON.parse(Application.PluginStorage.getItem(zoteroReturnKey + doc.DocID) || "null");
}

function citationMatchesOrigin(field, origin) {
  return origin.id ? citationId(field) === origin.id : String(field.Result.Text) === origin.text;
}

function originalCitation(doc, origin) {
  const expression = zoteroNavigationFields.citation;
  if (origin.start <= doc.Content.End) {
    const anchor = doc.Range(origin.start, origin.start);
    const local = containingField(anchor.Paragraphs.Item(1).Range.Fields, anchor, expression);
    if (local && local.Result.Start === origin.start && citationMatchesOrigin(local, origin)) return local;
  }

  // If the passage moved or WPS omits it from the local collection, use
  // Zotero's citation ID to find the same occurrence at its new position.
  let moved = null;
  let ambiguous = false;
  const fields = doc.Fields;
  for (let index = 1, count = fields.Count; index <= count; index++) {
    const candidate = fields.Item(index);
    if (!fieldMatches(candidate, expression) || !citationMatchesOrigin(candidate, origin)) continue;
    if (candidate.Result.Start === origin.start) return candidate;
    if (origin.id) {
      ambiguous ||= moved !== null;
      moved = candidate;
    }
  }
  if (ambiguous) throw new Error("找到多个原引文，请从正文重新跳转。");
  return moved;
}

function citationNumberOffset(citation, number) {
  const token = citation.visible.find(part => part.number === number);
  return token ? token.start : 1;
}

function showCitation(doc, result, offset) {
  const position = result.Start + Math.min(offset, result.End - result.Start);
  showRange(doc, doc.Range(position, position));
}

function returnToCitation(doc, previous) {
  if (!previous) throw new Error("请先从正文跳转到参考文献。");
  const origin = previous.origin;
  const field = originalCitation(doc, origin);
  if (!field) throw new Error("原引文的位置已变化，请从正文重新跳转。");

  const result = field.Result;
  const text = String(result.Text);
  const citation = citationNumbers(text);
  const offset = citation && text !== origin.text
    ? citationNumberOffset(citation, previous.number)
    : origin.offset;
  showCitation(doc, result, offset);
}

function followReferenceToCitation(doc, number) {
  const previous = lastCitation(doc);
  if (previous && previous.number === number) {
    const field = originalCitation(doc, previous.origin);
    if (field) {
      const result = field.Result;
      const text = String(result.Text);
      const citation = citationNumbers(text);
      // Following a bibliography number uses the current numbering, even
      // if Zotero has reassigned that number since the forward jump.
      if (citation && citation.options.includes(number)) {
        const offset = text === previous.origin.text
          ? previous.origin.offset : citationNumberOffset(citation, number);
        showCitation(doc, result, offset);
        return true;
      }
    }
  }

  // Document.Fields lists the main text fields in document order.
  const fields = doc.Fields;
  for (let index = 1, count = fields.Count; index <= count; index++) {
    const field = fields.Item(index);
    if (!fieldMatches(field, zoteroNavigationFields.citation)) continue;
    const result = field.Result;
    const citation = citationNumbers(result.Text);
    if (citation && citation.options.includes(number)) {
      showCitation(doc, result, citationNumberOffset(citation, number));
      return true;
    }
  }
  return false;
}

function OnZoteroReturn() {
  try {
    const doc = Application.ActiveDocument;
    if (!doc) throw new Error("请先打开文档。");
    returnToCitation(doc, lastCitation(doc));
  } catch (error) {
    Application.alert(error.message);
  }
}

function OnZoteroJump() {
  try {
    const doc = Application.ActiveDocument;
    if (!doc) throw new Error("请先打开含有 Zotero 引文的文档。");
    const selection = Application.Selection;
    const field = citationAtSelection(doc, selection);
    if (!field) throw new Error("请把光标放在一个 Zotero 引文编号上，再点「跳到参考文献」。");

    const result = field.Result;
    const text = String(result.Text);
    const citation = citationNumbers(text);
    if (!citation) throw new Error("此按钮适用于 [1]、[4,21] 等数字编号引文。");

    const origin = citationOrigin(field, selection.Start);
    const number = selectedNumber(citation, selection.Start - result.Start, selection.End - result.Start);
    if (number !== null) {
      jumpToReference(doc, number, origin);
      return;
    }

    const state = { docId: String(doc.DocID), origin, options: citation.options };
    Application.PluginStorage.setItem(zoteroChoiceKey, JSON.stringify(state));
    const url = new URL("choose.html", window.location.href).href;
    if (!Application.ShowDialog(url, "选择参考文献", 350, 175, true)) {
      throw new Error("请选中组合引文中的一个编号，再点「跳到参考文献」。");
    }
  } catch (error) {
    Application.alert(error.message);
  }
}

function OnZoteroChooseReference(number, state) {
  const doc = Application.ActiveDocument;
  if (!doc || String(doc.DocID) !== state.docId || !state.options.includes(number)) {
    throw new Error("选区已经变化，请回到正文重新选择引文。");
  }
  const field = citationAtSelection(doc, Application.Selection);
  if (!field || field.Result.Start !== state.origin.start || String(field.Result.Text) !== state.origin.text) {
    throw new Error("引文已经变化，请回到正文重新选择。");
  }
  const parsed = citationNumbers(field.Result.Text);
  const token = parsed && parsed.visible.find(part => part.number === number);
  const origin = token ? { ...state.origin, offset: token.start } : state.origin;
  jumpToReference(doc, number, origin);
}

function pointInsideRange(window, range, point) {
  const rect = window.GetPoint(range);
  return rect && rect.ScreenPixelsWidth > 0 && rect.ScreenPixelsHeight > 0 &&
    rect.ScreenPixelsLeft <= point.x && point.x < rect.ScreenPixelsLeft + rect.ScreenPixelsWidth &&
    rect.ScreenPixelsTop <= point.y && point.y < rect.ScreenPixelsTop + rect.ScreenPixelsHeight;
}

function pointOnReferenceNumber(doc, win, hit, entry, point) {
  if (entry.labelStart !== undefined) {
    return pointInsideRange(win, doc.Range(entry.labelStart, entry.labelEnd), point);
  }

  // A generated list label has no text range. WPS maps clicks in its gutter
  // to the first caret of the associated paragraph.
  if (hit.Start > entry.start || hit.End > entry.start) return false;
  const line = win.GetPoint(doc.Range(entry.start, entry.start));
  if (!line || line.ScreenPixelsHeight <= 0) return false;
  const gutter = line.ScreenPixelsHeight * Math.min(6, entry.listLabel.length + 1);
  return line.ScreenPixelsLeft - gutter <= point.x && point.x < line.ScreenPixelsLeft &&
    line.ScreenPixelsTop <= point.y && point.y < line.ScreenPixelsTop + line.ScreenPixelsHeight;
}

function referenceNumberAtPoint(doc, win, hit, paragraph, point) {
  const catalog = bibliographyCatalog(doc);
  for (const source of catalog.sources) {
    const entry = bibliographyEntry(doc, source, paragraph);
    if (entry && catalog.targets.get(entry.number) === entry.start &&
        pointOnReferenceNumber(doc, win, hit, entry, point)) {
      return entry.number;
    }
  }
  return null;
}

function navigateZoteroAtPoint(point) {
  const doc = Application.ActiveDocument;
  if (!doc) return false;
  const activeWindow = doc.ActiveWindow;
  const hit = activeWindow.RangeFromPoint(point.x, point.y);
  if (!hit || hit.StoryType !== 1) return false;

  const paragraph = hit.Paragraphs.Item(1).Range;
  const field = containingField(paragraph.Fields, hit, zoteroNavigationFields.citation);
  if (field) {
    const result = field.Result;
    const citation = citationNumbers(result.Text);
    if (!citation) return false;
    const token = citation.visible.find(part => {
      const range = doc.Range(result.Start + part.start, result.Start + part.end);
      return pointInsideRange(activeWindow, range, point);
    });
    if (!token) return false;
    jumpToReference(doc, token.number, citationOrigin(field, result.Start + token.start));
    return true;
  }

  const number = referenceNumberAtPoint(doc, activeWindow, hit, paragraph, point);
  return number !== null && followReferenceToCitation(doc, number);
}

function readZoteroGesture() {
  try {
    if (!Application.FileSystem.Exists(zoteroGestureMailbox)) return;
    const value = Application.FileSystem.ReadFile(zoteroGestureMailbox);
    if (!value || value === lastZoteroGesture) return;
    lastZoteroGesture = value;
    const point = JSON.parse(value);
    const age = Date.now() - point.time;
    if (!Number.isInteger(point.x) || !Number.isInteger(point.y) ||
        !Number.isFinite(age) || point.time < zoteroGestureStartedAt || age < 0 || age > 2000) return;
    navigateZoteroAtPoint(point);
  } catch (_) {
    // Normal WPS selection and the toolbar remain available outside a hit.
  }
}

function OnZoteroAddInLoad() {
  try {
    if (window.location.protocol !== "file:") return;
    const temp = String(Application.Env.GetTempPath()).replace(/[\\/]+$/, "");
    zoteroGestureMailbox = temp + "\\wps-zotero-gesture-1.1.json";
    zoteroGestureStartedAt = Date.now();
    setInterval(readZoteroGesture, 125);
  } catch (_) {
    return;
  }

  const handlers = {
    DocumentBeforeClose: invalidateBibliography,
    ContentChange: invalidateBibliography,
    WindowSelectionChange() {
      if (zoteroGestureReadPending) return;
      zoteroGestureReadPending = true;
      setTimeout(() => {
        zoteroGestureReadPending = false;
        readZoteroGesture();
      }, 65);
    }
  };
  for (const [event, handler] of Object.entries(handlers)) {
    try {
      Application.ApiEvent.AddApiEventListener(event, handler);
    } catch (_) {
      // Live field validation and the timer also work without the event.
    }
  }
}

