import '@fontsource/barlow/latin-400.css';
import '@fontsource/barlow/latin-500.css';
import '@fontsource/barlow/latin-600.css';
import '@fontsource/barlow/latin-ext-500.css';
import '@fontsource/exo-2/latin-500.css';
import '@fontsource/exo-2/latin-600.css';
import '@fontsource/exo-2/latin-700.css';
import '@fontsource/exo-2/latin-700-italic.css';
import '@fontsource/exo-2/latin-800-italic.css';
import '@fontsource/exo-2/latin-ext-700.css';
import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { branding } from '@branding';
import { App } from './App.tsx';
import { loadLogo } from './logo.ts';
import './styles.css';

document.title = branding.name;
document.querySelector<HTMLLinkElement>('link[rel=icon]')!.href = branding.favicon;

await loadLogo();

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <App />
  </StrictMode>,
);
