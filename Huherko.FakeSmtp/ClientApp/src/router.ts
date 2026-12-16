import { createRouter, createWebHashHistory } from 'vue-router';
import Home from '@/components/home/home.vue';
import Login from '@/components/login.vue';
import { getAccount } from './AccountState';

export const routes = [
    { path: '/', component: Home },
    { path: '/messages', component: Home },
    { path: '/messages/mailbox/:mailbox/folder/:folder', component: Home },
    { path: '/messages/mailbox/:mailbox/folder/:folder/message/:message', component: Home },
    { path: '/sessions', component: Home },
    { path: '/sessions/session/:sessionId', component: Home },
    { path: '/serverlog', component: Home },
    { path: '/users', component: Home },
    { path: '/user-groups', component: Home },
    { path: '/object-groups', component: Home },
    { path: '/listeners', component: Home },
    { path: '/tls-certificate', component: Home },
    { path: '/relay-rules', component: Home },
    { path: '/audit', component: Home },
    { path: '/message-reads', component: Home },
    { path: '/diagnostics', component: Home },
    { path: '/branding', component: Home },
    { path: '/entra', component: Home },
    { path: '/export-access', component: Home },
    { path: '/api-tokens', component: Home },
    { path: '/api-browser', component: Home },
    { path: '/wiki/:page(user|admin|clients|install|api|reference)', component: Home },
    { path: '/login', component: Login },
    { path: '/change-password', component: Login },
    { path: '/passkey-setup', component: Login },
    { path: '/passkeys', component: Home },
];

export const router = createRouter({
    history: createWebHashHistory(),
    routes: routes,
});

// Etap 3c: bez zalogowania widoczna jest tylko strona logowania; zaległa wymuszona zmiana hasła
// blokuje resztę UI (serwer i tak odrzuca wtedy API kodem 403).
router.beforeEach(async (to) => {
    let account;
    try {
        account = await getAccount();
    } catch {
        account = null;
    }

    if (!account?.isAuthenticated) {
        return to.path === '/login' ? true : { path: '/login', query: to.fullPath !== '/' ? { redirect: to.fullPath } : {} };
    }

    // ADR-076: konto wymaga passkey, a nie ma żadnego: do czasu rejestracji dostępna jest tylko ta strona.
    if (account.passkeyEnrollmentRequired && !account.mustChangePassword) {
        return to.path === '/passkey-setup' ? true : { path: '/passkey-setup', query: { redirect: to.path === '/login' ? '/' : to.fullPath } };
    }

    if (account.mustChangePassword) {
        return to.path === '/change-password' ? true : { path: '/change-password', query: { redirect: to.path === '/login' ? '/' : to.fullPath } };
    }

    if (to.path === '/login') {
        const redirect = typeof to.query.redirect === 'string' && to.query.redirect.startsWith('/') && !to.query.redirect.startsWith('//')
            ? to.query.redirect : '/';
        return redirect;
    }

    return true;
});

// Global router instance for class components
let globalRouter: any = null;

export function setGlobalRouter(r: any) {
    globalRouter = r;
}

export function getGlobalRouter() {
    return globalRouter;
}
