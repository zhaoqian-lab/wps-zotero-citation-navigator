"use strict";

function GetZoteroRibbonIcon(control) {
  switch (control.Id) {
    case "ZoteroJumpToReference":
      return "images/jump-to-reference.png";
    case "ZoteroReturnToCitation":
      return "images/return-to-citation.png";
    default:
      return "";
  }
}
