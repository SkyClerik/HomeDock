const HELPER_DIR = 'helper/';

// Словарь эмоций/артов персонажа
const HELPER_ARTS = {
  default: 'https://raw.githubusercontent.com/SkyClerik/HomeDock/main/docs/default.webp',
  welcome: 'https://raw.githubusercontent.com/SkyClerik/HomeDock/main/docs/welcome.webp',
  update:  'https://raw.githubusercontent.com/SkyClerik/HomeDock/main/docs/update.webp',
  error:   'https://raw.githubusercontent.com/SkyClerik/HomeDock/main/docs/error.webp',
  work:    'https://raw.githubusercontent.com/SkyClerik/HomeDock/main/docs/attention.webp'
};
window.HELPER_ARTS = HELPER_ARTS;

window.showHelper = async function (options = {}) {
  const {
    contentFile = 'welcome.html',
    html = null, // Если передан html напрямую — не грузим файл
    title = '👋 Добро пожаловать в Home DOCK',
    artUrl = HELPER_ARTS.default,
    buttonText = 'Понятно',
    buttons = null, // Массив кнопок: [{ text, primary, onClick }]
    onClose = null
  } = options;

  const cssPath = `${HELPER_DIR}tutorial.css`;
  if (!document.querySelector(`link[href="${cssPath}"]`)) {
    const link = document.createElement('link');
    link.rel = 'stylesheet';
    link.href = cssPath;
    document.head.appendChild(link);
  }

  let bodyHtml = html;
  if (bodyHtml === null) {
    const filePath = contentFile.startsWith(HELPER_DIR) ? contentFile : `${HELPER_DIR}${contentFile}`;
    bodyHtml = `<p>Файл <code>${filePath}</code> не найден.</p>`;
    try {
      const textRes = await fetch(filePath);
      if (textRes.ok) {
        const rawText = await textRes.text();
        bodyHtml = (filePath.endsWith('.md') && typeof marked !== 'undefined')
          ? marked.parse(rawText)
          : rawText;
      }
    } catch (e) {}
  }

  const existing = document.getElementById('vn-helper-modal');
  if (existing) existing.remove();

  const modal = document.createElement('div');
  modal.id = 'vn-helper-modal';
  modal.className = 'settings-modal-backdrop open';

  const btnList = Array.isArray(buttons) && buttons.length > 0
    ? buttons
    : [{ text: buttonText, primary: true, onClick: onClose }];

  const footerButtonsHtml = btnList.map((b, idx) => `
    <button type="button" class="${b.primary !== false ? 'settings-save-btn' : 'srv-btn'}" data-vn-btn="${idx}">
      ${b.text}
    </button>
  `).join('');

  modal.innerHTML = `
    <div class="settings-modal vn-modal-box">
      <div class="vn-left-art">
        <img src="${artUrl}" alt="Character">
      </div>

      <div class="vn-right-dialog">
        <div class="vn-header">
          <h3>${title}</h3>
        </div>

        <div class="vn-scroll-text">
          ${bodyHtml}
        </div>

        <div class="vn-footer" style="display: flex; gap: 10px; justify-content: flex-end;">
          ${footerButtonsHtml}
        </div>
      </div>
    </div>
  `;
  document.body.appendChild(modal);

  modal.querySelectorAll('[data-vn-btn]').forEach(btnEl => {
    btnEl.addEventListener('click', async () => {
      const idx = Number(btnEl.getAttribute('data-vn-btn'));
      const cfg = btnList[idx];
      modal.remove();
      if (cfg && typeof cfg.onClick === 'function') {
        await cfg.onClick();
      }
    });
  });
};


document.addEventListener('DOMContentLoaded', async () => {
  const SETTINGS_FILE = 'settings.json';
  const MANIFEST_FILE = 'manifest.json';

  let settings = {};
  let manifest = {};

  try {
    const [setRes, manRes] = await Promise.all([
      fetch(SETTINGS_FILE),
      fetch(MANIFEST_FILE)
    ]);
    if (setRes.ok) settings = await setRes.json();
    if (manRes.ok) manifest = await manRes.json();
  } catch (e) {}

  const currentVersion = String(manifest.version || '0');
  const savedVersion = String(settings.lastSeenVersion || '0');
  const appName = manifest.name || 'Home DOCK';

  if (savedVersion === currentVersion) return;

  const saveVersion = async () => {
    try {
      const res = await fetch(SETTINGS_FILE);
      const freshSettings = res.ok ? await res.json() : {};
      delete freshSettings.tutorialRead;
      freshSettings.lastSeenVersion = currentVersion;

      if (typeof window.saveTabData === 'function') {
        await window.saveTabData(SETTINGS_FILE, freshSettings);
      }
    } catch (e) {}
  };

    // Выносим показ окна "Что нового" в отдельную функцию
  const showWhatsNew = () => {
    window.showHelper({
      contentFile: 'whats-new.html',
      title: `🚀 Что нового в ${appName} v${currentVersion}`,
      artUrl: HELPER_ARTS.update,
      buttonText: 'Круто, погнали!',
      onClose: saveVersion // Записываем версию в JSON, когда пользователь дочитает и нажмет кнопку
    });
  };

  // Показ приветствия
  if (savedVersion === '0') {
    window.showHelper({
      contentFile: 'welcome.html',
      title: `👋 Добро пожаловать в ${appName} v${currentVersion}`,
      artUrl: HELPER_ARTS.welcome,
      buttonText: 'Далее: что нового →',
      onClose: () => {
        // При нажатии кнопки сразу запускаем второе окно!
        showWhatsNew();
      }
    });
  } else {
    // Если приветствие уже было, но версия обновилась — показываем сразу "Что нового"
    showWhatsNew();
  }

});
