import { createApp } from 'vue';
import { createPinia } from 'pinia';
import App from './App.vue';
import router from './router';
import { bootstrapSessionToken } from './api/sessionToken';
import './style.css';

bootstrapSessionToken();

const app = createApp(App);
app.use(createPinia());
app.use(router);
app.mount('#app');
