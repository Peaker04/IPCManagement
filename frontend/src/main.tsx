import React from 'react';
import ReactDOM from 'react-dom/client';
import App from './App';
import { startServerWarmup } from './api/serverWarmup';

void startServerWarmup();

const rootElement = document.getElementById('root');
if (rootElement) {
  ReactDOM.createRoot(rootElement).render(
    <React.StrictMode>
      <App />
    </React.StrictMode>
  );
}
