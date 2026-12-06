// Slide rotation, swipe handling and listener cleanup.

const AUTO_ROTATE_DELAY_MS = 6000;
const SWIPE_THRESHOLD_PX = 40;
const activeCarousels = new Map();

function createCarousel(root) {
    const slides = [...root.querySelectorAll('[data-carousel-slide]')];
    const dots = [...root.querySelectorAll('[data-carousel-dot]')];
    const prevBtn = root.querySelector('[data-carousel-prev]');
    const nextBtn = root.querySelector('[data-carousel-next]');

    if (slides.length <= 1) {
        return { destroy() {} };
    }

    let currentIndex = 0;
    let timer = null;
    const motion = window.matchMedia('(prefers-reduced-motion: reduce)');
    let paused = motion.matches;
    let focused = false;
    const pauseBtn = root.querySelector('[data-carousel-pause]');
    function updatePauseButton() {
        pauseBtn?.setAttribute('aria-label', paused ? 'Play slideshow' : 'Pause slideshow');
        pauseBtn?.setAttribute('aria-pressed', String(paused));
        const icon = pauseBtn?.querySelector('[data-carousel-pause-icon]');
        if (icon) icon.textContent = paused ? '▷' : 'Ⅱ';
    }
    const abortController = new AbortController();
    const { signal } = abortController;

    function showSlide(targetIndex) {
        const count = slides.length;
        currentIndex = ((targetIndex % count) + count) % count;

        slides.forEach((slide, idx) => {
            const active = idx === currentIndex;
            slide.classList.toggle('is-active', active);
            slide.setAttribute('aria-hidden', String(!active));
            slide.inert = !active;
        });
        dots.forEach((dot, idx) => dot.setAttribute('aria-current', String(idx === currentIndex)));
    }

    function stopTimer() {
        root.setAttribute('data-carousel-playing', 'false');
        if (timer !== null) {
            clearInterval(timer);
            timer = null;
        }
    }

    function startTimer() {
        stopTimer();
        if (paused || focused || document.hidden) return;
        root.setAttribute('data-carousel-playing', 'true');
        timer = setInterval(() => {
            showSlide(currentIndex + 1);
        }, AUTO_ROTATE_DELAY_MS);
    }

    prevBtn?.addEventListener('click', () => {
        showSlide(currentIndex - 1);
        startTimer();
    }, { signal });

    nextBtn?.addEventListener('click', () => {
        showSlide(currentIndex + 1);
        startTimer();
    }, { signal });

    dots.forEach((dot, idx) => {
        dot.addEventListener('click', () => {
            showSlide(idx);
            startTimer();
        }, { signal });
    });

    pauseBtn?.addEventListener('click', () => {
        paused = !paused;
        if (!paused) focused = false;
        updatePauseButton();
        startTimer();
    }, { signal });
    root.addEventListener('focusin', event => {
        focused = event.target.matches?.(':focus-visible') ?? false;
        startTimer();
    }, { signal });
    root.addEventListener('focusout', event => {
        focused = root.contains(event.relatedTarget) && (event.relatedTarget?.matches?.(':focus-visible') ?? false);
        startTimer();
    }, { signal });
    document.addEventListener('visibilitychange', startTimer, { signal });
    motion.addEventListener('change', event => {
        if (event.matches) { paused = true; updatePauseButton(); startTimer(); }
    }, { signal });

    let touchStartX = 0;
    let touchStartY = 0;

    root.addEventListener('touchstart', event => {
        const touch = event.changedTouches?.[0];
        if (touch) {
            touchStartX = touch.screenX;
            touchStartY = touch.screenY;
        }
        stopTimer();
    }, { passive: true, signal });

    root.addEventListener('touchcancel', startTimer, { passive: true, signal });

    root.addEventListener('touchend', event => {
        const touch = event.changedTouches?.[0];
        if (touch) {
            const diffX = touch.screenX - touchStartX;
            const diffY = touch.screenY - touchStartY;
            if (Math.abs(diffX) > Math.abs(diffY) && Math.abs(diffX) > SWIPE_THRESHOLD_PX) {
                showSlide(currentIndex + (diffX < 0 ? 1 : -1));
            }
        }
        startTimer();
    }, { passive: true, signal });

    updatePauseButton();
    showSlide(0);
    startTimer();

    return {
        destroy() {
            stopTimer();
            abortController.abort();
        }
    };
}

export function initCarousel() {
    document.querySelectorAll('[data-carousel]').forEach(el => {
        if (!activeCarousels.has(el)) {
            activeCarousels.set(el, createCarousel(el));
        }
    });
}

export function cleanupCarousel() {
    for (const carousel of activeCarousels.values()) {
        carousel.destroy();
    }
    activeCarousels.clear();
}
