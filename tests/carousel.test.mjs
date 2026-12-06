import test from 'node:test';
import assert from 'node:assert/strict';
import { initCarousel, cleanupCarousel } from '../JASIntWeb/wwwroot/js/modules/carousel.js';

class Element extends EventTarget {
    attrs = {}; classes = new Set(); inert = false;
    classList = { toggle: (key, on) => on ? this.classes.add(key) : this.classes.delete(key) };
    setAttribute(key, value) { this.attrs[key] = value; }
    querySelector(selector) { return this.children?.[selector] ?? null; }
    matches() { return true; }
    contains(target) { return target === this; }
}
function fixture(reduced = false, count = 3) {
    const root = new Element();
    const slides = Array.from({length: count}, () => new Element());
    const dots = Array.from({length: count}, () => new Element());
    const next = new Element(), prev = new Element(), pause = new Element(), icon = new Element();
    pause.children = {'[data-carousel-pause-icon]':icon};
    root.children = {'[data-carousel-next]':next,'[data-carousel-prev]':prev,'[data-carousel-pause]':pause};
    root.querySelectorAll = selector => selector === '[data-carousel-slide]' ? slides : dots;
    const doc = new Element(); doc.hidden = false; doc.querySelectorAll = () => [root];
    const motion = new Element(); motion.matches = reduced;
    globalThis.document = doc; globalThis.window = {matchMedia: () => motion};
    let tick; let active = false;
    const originalSet = globalThis.setInterval, originalClear = globalThis.clearInterval;
    globalThis.setInterval = callback => { tick = callback; active = true; return 1; };
    globalThis.clearInterval = () => { active = false; };
    initCarousel();
    return {root,slides,dots,next,prev,pause,doc, tick:()=>tick?.(), active:()=>active, cleanup:()=>{cleanupCarousel();globalThis.setInterval=originalSet;globalThis.clearInterval=originalClear;}};
}

test('manual navigation wraps and removes inactive slides from keyboard access', () => {
    const f = fixture();
    try {
        f.prev.dispatchEvent(new Event('click'));
        assert.equal(f.slides[2].inert, false);
        assert.equal(f.slides[0].inert, true);
        assert.equal(f.dots[2].attrs['aria-current'], 'true');
        f.next.dispatchEvent(new Event('click'));
        assert.equal(f.slides[0].inert, false);
        assert.equal(f.slides[2].attrs['aria-hidden'], 'true');
    } finally { f.cleanup(); }
});
test('rotation pauses for focus, explicit pause and hidden documents', () => {
    const f = fixture();
    try {
        assert.equal(f.active(), true);
        f.root.dispatchEvent(new Event('focusin'));
        assert.equal(f.active(), false);
        f.root.dispatchEvent(new Event('focusout'));
        assert.equal(f.active(), true);
        f.pause.dispatchEvent(new Event('click'));
        assert.equal(f.active(), false);
        assert.equal(f.pause.attrs['aria-label'], 'Play slideshow');
        f.pause.dispatchEvent(new Event('click'));
        f.doc.hidden = true; f.doc.dispatchEvent(new Event('visibilitychange'));
        assert.equal(f.active(), false);
    } finally { f.cleanup(); }
});
test('reduced motion starts paused and cleanup removes controls listeners', () => {
    const f = fixture(true);
    try {
        assert.equal(f.active(), false);
        assert.equal(f.pause.attrs['aria-pressed'], 'true');
        cleanupCarousel();
        f.next.dispatchEvent(new Event('click'));
        assert.equal(f.slides[0].inert, false);
    } finally { f.cleanup(); }
});

test('hover and pointer focus do not stall automatic rotation', () => {
    const f = fixture();
    try {
        f.root.matches = () => false;
        f.root.dispatchEvent(new Event('mouseenter'));
        f.root.dispatchEvent(new Event('focusin'));
        assert.equal(f.active(), true);
        f.tick();
        assert.equal(f.dots[1].attrs['aria-current'], 'true');
        const movedFocus = new Event('focusout');
        Object.defineProperty(movedFocus, 'relatedTarget', {value: f.root});
        f.root.dispatchEvent(movedFocus);
        f.root.dispatchEvent(new Event('focusin'));
        f.next.dispatchEvent(new Event('click'));
        assert.equal(f.active(), true);
        f.tick();
        assert.equal(f.dots[0].attrs['aria-current'], 'true');
        assert.equal(f.root.attrs['data-carousel-playing'], 'true');
    } finally { f.cleanup(); }
});
test('explicit play resumes rotation even while a control keeps focus', () => {
    const f = fixture();
    try {
        f.root.dispatchEvent(new Event('focusin'));
        f.pause.dispatchEvent(new Event('click'));
        f.pause.dispatchEvent(new Event('click'));
        assert.equal(f.active(), true);
        f.tick();
        assert.equal(f.dots[1].attrs['aria-current'], 'true');
    } finally { f.cleanup(); }
});
