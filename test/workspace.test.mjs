import test from "node:test";
import assert from "node:assert/strict";
import {execFileSync} from "node:child_process";
import {readFileSync} from "node:fs";
import {fileURLToPath} from "node:url";
const root = new URL("../",import.meta.url);
const read = path => readFileSync(new URL(path,root),"utf8");
const cli = fileURLToPath(new URL("bin/deepdive.mjs",root));
test("the distribution ships one assistant and one target selector",()=>{
  const pkg=JSON.parse(read("package.json"));
  assert.deepEqual(pkg.files.filter(x=>x.endsWith(".exe") && !x.startsWith("host/")),["overlay/bin/DeepDive.exe"]);
  const help=cmd=>execFileSync(process.execPath,[cli,cmd,"--help"],{encoding:"utf8"});
  assert.match(help("window"),/Ctrl\+G/);
  assert.equal(help("window"),help("game"));
});
test("live window tasks are scoped, with no global input fallback",()=>{
  for(const name of ["WindowTarget","Workspace","WindowShot","Conversation"]){
    const source=read("overlay/"+name+".cs");
    assert.doesNotMatch(source,/SetCursorPos\s*\(|SendInput\s*\(|mouse_event\s*\(|Clipboard\.|Process\.Start\s*\(|SetForegroundWindow\s*\(/);
    assert.doesNotMatch(source,/PUKEY|UINavSettings/);
  }
  assert.match(read("overlay/WindowShot.cs"),/CreateForWindow\(hwnd/);
  assert.match(read("overlay/DeepDiveOverlay.cs"),/Cursors\.Arrow/);
});
