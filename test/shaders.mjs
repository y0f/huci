// Runs the published model in Chrome, on the processor instead of a graphics card, and
// checks the tokenizer and the shaders against the reference values from the export.
//
//     npm install --no-save playwright-core
//     node test/shaders.mjs
import { createServer } from "node:http";
import { readFile } from "node:fs/promises";
import { chromium } from "playwright-core";

const script = await readFile(new URL("../web/huci.js", import.meta.url));
const server = createServer((request, response) => {
  if (request.url === "/") response.setHeader("Content-Type", "text/html").end("<!doctype html><title>Test</title>");
  else if (request.url === "/huci.js") response.setHeader("Content-Type", "text/javascript").end(script);
  else response.writeHead(404).end();
});
await new Promise(done => server.listen(0, "127.0.0.1", done));

const browser = await chromium.launch({ channel: "chrome", args: ["--use-angle=swiftshader", "--enable-unsafe-swiftshader"] });
let passed = false;
try {
  const page = await browser.newPage();
  await page.goto(`http://127.0.0.1:${server.address().port}/`);
  const result = await page.evaluate(async () => {
    const { Huci, Chat } = await import("/huci.js");
    const huci = await Huci.load(document.createElement("canvas"));
    const test = await huci.selfTest();
    let answer = "";
    for await (const piece of new Chat(huci).say("hi huci")) answer += piece;
    return { ...test, answer };
  });
  console.log(result);
  passed = result.passed && result.answer.trim() !== "";
} finally {
  await browser.close();
  server.close();
}
if (!passed) {
  console.error("The shaders or the tokenizer do not match the reference.");
  process.exitCode = 1;
}
