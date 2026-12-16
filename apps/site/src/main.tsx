import React from 'react';
import { createRoot } from 'react-dom/client';
import './index.css';
import { App } from './App';
import { initializeLanguage } from './lib/i18n';
import { Seo } from './components/Seo';

initializeLanguage();

createRoot(document.getElementById('root')!).render(
  <React.StrictMode>
    <Seo />
    <App />
  </React.StrictMode>,
);
