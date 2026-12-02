(function installAppearance() {
  if (location.protocol !== 'https:' || location.hostname !== 'weread.qq.com') return;
  const commentPanel = '.reader_float_review_with_range_panel_wrapper, .reviews_panel, ' +
    '.reader_float_top_reviews_panel_wrapper .top_reviews_panel, .reader_float_panel_reviewDetail, ' +
    '.comment_detail_float_panel_reviewDetail, .readerReviewDetailPanel';
  if (!window.qingduCanPageWithWheel) {
    const readerRoot = '.readerChapterContent, .wr_horizontalReader';
    const isPageTarget = target => {
      if (!(target instanceof Element) || target.closest(commentPanel)) return false;
      for (let element = target; element && element !== document.body && element !== document.documentElement;
           element = element.parentElement) {
        if (element.scrollHeight > element.clientHeight &&
            /^(auto|scroll|overlay)$/.test(getComputedStyle(element).overflowY) &&
            !element.matches(readerRoot) && !element.querySelector(readerRoot)) return false;
      }
      return true;
    };

    window.qingduCanPageWithWheel = (x, y) =>
      location.pathname.startsWith('/web/reader/') && isPageTarget(document.elementFromPoint(x, y));

    // The native window owns vertical wheel input over the book.
    window.addEventListener('wheel', event => {
      if (!location.pathname.startsWith('/web/reader/') ||
          event.altKey || event.ctrlKey || event.metaKey || event.shiftKey ||
          Math.abs(event.deltaY) <= Math.abs(event.deltaX) || !isPageTarget(event.target)) return;
      event.preventDefault();
      event.stopImmediatePropagation();
    }, {capture: true, passive: false});
  }
  // WebView2 can run document-created scripts before the parser creates <html>.
  // Observe only until that first node exists, before page scripts measure text.
  if (!document.documentElement) {
    const observer = new MutationObserver(() => {
      if (!document.documentElement) return;
      observer.disconnect();
      installAppearance();
    });
    observer.observe(document, { childList: true });
    return;
  }
  // Install before site scripts measure text and cache canvas page coordinates.
  // document.body does not exist yet at documentStart; use documentElement below.
  const settings = __READER_SETTINGS__;
  const colors = ['#D4AF37', '#FFFFFF', '#202124', '#A0A0A0', '#7CBF88', '#82B1FF'];
  const textColor = colors.includes(settings.textColor) ? settings.textColor : colors[0];
  const rgb = [1, 3, 5].map(offset => parseInt(textColor.slice(offset, offset + 2), 16) / 255);
  const id = 'qingdu-appearance';
  let style = document.getElementById(id);
  if (!style) {
    style = document.createElement('style');
    style.id = id;
    (document.head || document.documentElement).appendChild(style);
  }
  // The official reader paints some text into a dedicated canvas layer.
  // Recolor only that layer, preserving its original alpha and antialiased edges.
  if (!document.getElementById('qingdu-text-filters')) {
    const svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
    svg.id = 'qingdu-text-filters';
    svg.setAttribute('aria-hidden', 'true');
    svg.setAttribute('width', '0');
    svg.setAttribute('height', '0');
    svg.style.cssText = 'position:absolute;pointer-events:none;overflow:hidden';
    svg.innerHTML = `<defs>
      <filter id="qingdu-gold-text" color-interpolation-filters="sRGB">
        <feColorMatrix in="SourceGraphic" result="gold" type="matrix" values="
          0 0 0 0 0.831373
          0 0 0 0 0.686275
          0 0 0 0 0.215686
          0 0 0 1 0" />
      </filter>
    </defs>`;
    (document.body || document.documentElement).appendChild(svg);
  }
  // Update the existing filter too: changing the menu must recolor already-painted canvas text.
  const filters = document.getElementById('qingdu-text-filters');
  filters.querySelector('feColorMatrix').setAttribute('values',
    `0 0 0 0 ${rgb[0]} 0 0 0 0 ${rgb[1]} 0 0 0 0 ${rgb[2]} 0 0 0 1 0`);
  const readingStyle = `
    /* Keep layout boxes intact: the reader measures them for canvas pagination. */
    body:has(.readerChapterContent, .wr_horizontalReader) :is(.readerTopBar, .readerControls, .readerBottomBar, .wr_reader_float_corner_bookmark_wrapper),
    body:has(.readerChapterContent, .wr_horizontalReader) :is(.readerTopBar, .readerControls, .readerBottomBar, .wr_reader_float_corner_bookmark_wrapper) * {
      visibility: hidden !important;
      pointer-events: none !important;
    }

    .preRenderContainer .preRenderContent,
    .preRenderContainer .preRenderContent :is(p, span, div, a, h1, h2, h3, h4, h5, h6),
    .readerChapterContent .renderTargetContent,
    .readerChapterContent .renderTargetContent :is(p, span, div, a, h1, h2, h3, h4, h5, h6),
    .readerChapterContent .renderTargetPageInfo_header {
      font-family: "PingFang SC", -apple-system, "Microsoft YaHei", "Helvetica Neue", sans-serif !important;
      font-weight: 500 !important;
    }
    .preRenderContainer .preRenderContent p,
    .readerChapterContent .renderTargetContent p {
      line-height: 1.55 !important;
      margin-bottom: 0.6em !important;
    }
    .preRenderContainer .preRenderContent p:last-child,
    .readerChapterContent .renderTargetContent p:last-child {
      margin-bottom: 0 !important;
    }
    /* Chapter-level text fill would also be inherited by WeRead's comment popups. */
    .readerChapterContent .renderTargetContent,
    .readerChapterContent .renderTargetContent :is(p, span, div, a, h1, h2, h3, h4, h5, h6, pre, code),
    .readerChapterContent .renderTargetPageInfo_header,
    .readerChapterContent .renderTargetPageInfo_header * {
      text-shadow: none !important;
      color: ${textColor} !important;
      -webkit-text-fill-color: ${textColor} !important;
    }
    .readerChapterContent .wr_canvasContainer canvas {
      filter: url('#qingdu-gold-text') !important;
    }
    .wr_horizontalReader .renderTarget_pager_button,
    .readerContentHeader .readerHeaderButton,
    .readerFooter_button[title="上一页"],
    .readerFooter_button[title="下一页"] {
      display: none !important;
    }
  `;
  // Scope to the reader. Bookstore, QR login, notes and dialogs keep their own backgrounds.
  style.textContent = readingStyle + (settings.transparent ? `
    html:has(.readerChapterContent),
    html:has(.wr_horizontalReader),
    body:has(.readerChapterContent),
    body:has(.wr_horizontalReader),
    .app:has(.readerChapterContent),
    .app:has(.wr_horizontalReader),
    .readerContent, .readerChapterContent, .readerChapterContent_container,
    .wr_horizontalReader, .wr_horizontalReader_app_content, .wr_horizontalReader .renderTargetContainer,
    .wr_horizontalReader .renderTargetContent,
    .app_content:has(.readerChapterContent),
    .app_content:has(.wr_horizontalReader) {
      background: transparent !important;
      box-shadow: none !important;
    }
    body:has(.readerChapterContent), body:has(.wr_horizontalReader) {
      background: rgba(28, 28, 30, ${settings.opacity}) !important;
    }
    body.wr_whiteTheme:has(.readerChapterContent),
    body.wr_whiteTheme:has(.wr_horizontalReader),
    body:has(.wr_whiteTheme .readerChapterContent),
    body:has(.wr_whiteTheme .wr_horizontalReader) {
      background: rgba(255, 255, 255, ${settings.opacity}) !important;
    }
    .readerTopBar {
      background: rgba(28, 28, 30, ${settings.opacity}) !important;
      border-bottom-color: transparent !important;
      box-shadow: none !important;
    }
    .wr_whiteTheme .readerTopBar { background: rgba(255, 255, 255, ${settings.opacity}) !important; }
  ` : '');
})();
