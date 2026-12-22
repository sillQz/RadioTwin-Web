import { lessons } from "./lessons.js";
import { mountBoard } from "./board.js";

const $ = (id) => document.getElementById(id);
const number = (n) => String(n).padStart(2, "0");
const fmt = new Intl.NumberFormat("ru", { maximumFractionDigits: 2, minimumFractionDigits: 2 });
const key = "radiotwin-academy-v1";
const load = () => {
  try {
    const saved = JSON.parse(localStorage.getItem(key)) || {};
    const done = Array.isArray(saved.done) ? saved.done.filter(n => Number.isInteger(n) && n > 0 && n <= lessons.length) : [];
    return { done: [...new Set(done)], last: Number.isInteger(saved.last) && lessons[saved.last - 1] ? saved.last : 1 };
  } catch { return { done: [], last: 1 }; }
};
const state = load();
function save() {
  try { localStorage.setItem(key, JSON.stringify(state)); } catch { /* This session remains usable. */ }
}
const figures = {
  schematic: ["schematic.webp", "Лист принципиальной схемы часов-термометра в RadioTwin"],
  layers: ["copper.webp", "Верхняя медь платы часов-термометра в редакторе PCB"],
  assembly: ["assembly.webp", "Восстановленный печатный узел установлен в корпус часов-термометра"]
};
function paintNav(current) {
  $("catalog").innerHTML = lessons.map((row, i) => {
    const n = i + 1;
    return `<a href="#lesson/${n}" class="card"><div class="row"><span>${number(n)} · ${row.tag}</span><span class="${state.done.includes(n) ? "done" : ""}">${state.done.includes(n) ? "Пройдено ✓" : "↗"}</span></div><h3>${row.title}</h3><p>${row.intro}</p></a>`;
  }).join("");
  $("lesson-nav").innerHTML = lessons.map((row, i) => {
    const n = i + 1;
    return `<a href="#lesson/${n}" class="side-link" aria-label="Занятие ${n}. ${row.title}" ${current === n ? 'aria-current="page"' : ""}><b>${number(n)}</b><span>${row.title}</span>${state.done.includes(n) ? '<small class="done" aria-label="пройдено">✓</small>' : ""}</a>`;
  }).join("");
  $("progress").value = state.done.length;
  $("progress-label").textContent = `Пройдено ${state.done.length} из ${lessons.length}`;
  const next = !state.done.includes(state.last) ? state.last : lessons.findIndex((_, i) => !state.done.includes(i + 1)) + 1;
  $("start").href = next ? `#lesson/${next}` : "#program";
  $("start").textContent = next ? (state.last > 1 || state.done.length ? "Продолжить обучение →" : "Начать обучение →") : "К программе курса →";
}

function configureLab() {
  const inputs = [...$("lesson").querySelectorAll(".sliders input")];
  if (!inputs.length) return;
  const recalc = () => {
    const [vin, r1, r2] = inputs.map(el => Number(el.value));
    $("vin-value").textContent = fmt.format(vin);
    $("r1-value").textContent = fmt.format(r1);
    $("r2-value").textContent = fmt.format(r2);
    const amps = vin / (r1 + r2);
    $("voltage").textContent = `VOUT ${fmt.format(amps * r2)} В`;
    $("current").textContent = `I ${fmt.format(amps)} мА`;
    $("power").textContent = `P₂ ${fmt.format(amps * amps * r2)} мВт`;
  };
  for (const el of inputs) el.addEventListener("input", recalc);
  recalc();
}
const lab = `<section class="lab"><h2>Тренажёр делителя</h2><div class="sliders">
  <label for="vin">VIN · <span id="vin-value"></span> В<input id="vin" type="range" min="1" max="12" step="0.1" value="5"></label>
  <label for="r1">R1 · <span id="r1-value"></span> кОм<input id="r1" type="range" min="0.5" max="5" step="0.1" value="1"></label>
  <label for="r2">R2 · <span id="r2-value"></span> кОм<input id="r2" type="range" min="0.5" max="5" step="0.1" value="1"></label>
  </div><div class="readings"><output id="voltage" for="vin r1 r2"></output><output id="current" for="vin r1 r2"></output><output id="power" for="vin r1 r2"></output></div></section>`;

function showLesson(n) {
  const row = lessons[n - 1];
  state.last = n;
  save();
  const figure = figures[row.figure];
  const article = $("lesson");
  article.innerHTML = `<div class="eyebrow">ЗАНЯТИЕ ${number(n)} / 10 · ${row.tag}</div>
    <h1>${row.title}</h1><p class="intro">${row.intro}</p>
    <p>${row.theory}</p>
    ${figure ? `<figure class="lesson-figure"><img src="assets/${figure[0]}" alt="${figure[1]}"><figcaption>${figure[1]}</figcaption></figure>` : ""}
    <h2>Практика в RadioTwin</h2><ol>${row.steps.map(step => `<li>${step}</li>`).join("")}</ol>
    <div class="actions"><a href="../" class="primary" target="_blank" rel="noopener">Открыть САПР ↗</a><a href="assets/Divider.rtwin.json" class="quiet" download>Учебный файл ↓</a></div>
    ${row.lab ? lab : ""}
    <div class="checkpoint"><strong>Результат занятия</strong><p>${row.check}</p></div>
    <section class="quiz"><h2>Проверьте себя</h2><form id="quiz-form">
    <fieldset><legend>${row.question}</legend>
    ${row.options.map((option, i) => `<label><input type="radio" required name="answer" value="${i}">${option}</label>`).join("")}
    </fieldset><p id="feedback" role="status">${state.done.includes(n) ? "Занятие пройдено." : ""}</p><button class="primary">Проверить ответ</button>
    </form></section>
    <div class="lesson-bottom"><a class="quiet" href="${n > 1 ? "#lesson/" + (n - 1) : "#program"}">${n > 1 ? "← Предыдущее занятие" : "← Программа курса"}</a>
    <a class="quiet" href="${n < lessons.length ? "#lesson/" + (n + 1) : "#program"}">${n < lessons.length ? "Следующее занятие →" : "К программе курса →"}</a></div>`;
  configureLab();
  $("quiz-form").addEventListener("submit", (event) => {
    event.preventDefault();
    const answer = new FormData(event.currentTarget).get("answer");
    const correct = answer !== null && Number(answer) === row.answer;
    if (correct && !state.done.includes(n)) {
      state.done.push(n);
      save();
      paintNav(n);
    }
    $("feedback").textContent = correct ? `Верно. ${row.why}` : "Пока неверно. Сверьтесь с объяснением и попробуйте ещё раз.";
    $("feedback").classList.toggle("done", correct);
  });
}

function navigate() {
  const n = Number(location.hash.match(/^#lesson\/(\d+)$/)?.[1]);
  const inLesson = Number.isInteger(n) && n > 0 && n <= lessons.length;
  $("home").hidden = inLesson;
  $("classroom").hidden = !inLesson;
  paintNav(inLesson ? n : null);
  if (inLesson) {
    showLesson(n);
    document.title = `${lessons[n - 1].title} — RadioTwin Academy`;
    window.scrollTo({ top: 0, behavior: "instant" });
    $("lesson").focus({ preventScroll: true });
  } else {
    document.title = "RadioTwin Academy — основы моделирования";
    const anchor = document.getElementById(location.hash.slice(1));
    if (anchor) requestAnimationFrame(() => anchor.scrollIntoView());
    else window.scrollTo({ top: 0, behavior: "instant" });
  }
}

window.addEventListener("hashchange", navigate);
navigate();
mountBoard($("board")).catch(() => { /* The still image remains available. */ });
