import { createRouter, createWebHistory } from 'vue-router';
import WorkspacePage from '../pages/WorkspacePage.vue';
import EditorPage from '../pages/EditorPage.vue';
import RunsPage from '../pages/RunsPage.vue';
import SettingsPage from '../pages/SettingsPage.vue';

const router = createRouter({
  history: createWebHistory(),
  routes: [
    { path: '/', name: 'workspace', component: WorkspacePage, meta: { title: 'Workspace | DevCompass' } },
    { path: '/editor', name: 'editor', component: EditorPage, meta: { title: 'Editor | DevCompass' } },
    { path: '/runs', name: 'runs', component: RunsPage, meta: { title: 'Runs | DevCompass' } },
    { path: '/settings', name: 'settings', component: SettingsPage, meta: { title: 'Settings | DevCompass' } }
  ]
});

router.afterEach((to) => {
  const title = typeof to.meta.title === 'string' ? to.meta.title : 'DevCompass';
  document.title = title;
});

export default router;
