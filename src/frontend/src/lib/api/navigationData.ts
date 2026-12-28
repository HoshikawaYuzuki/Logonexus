import { getAgenda } from './calendarApi';
import { loadNoteBrowser } from './notesApi';
import { listTasks } from './tasksApi';
import { buildCalendarMonthGrid, buildCalendarRangeBounds } from '../utils/workspaceHelpers';

// One handoff belongs to an accepted navigation, never a reusable data cache.
let scope = '';
const handoffs = new Map<string, Promise<unknown>>();
const key = (kind: string, user: string, ws: string, args: unknown[]) => JSON.stringify([kind,user,ws,...args]);
export function resetNavigationData() { handoffs.clear(); }
export function setNavigationScope(user: string, ws: string) {
  const next = JSON.stringify([user,ws]);
  if (scope !== next) { resetNavigationData(); scope = next; }
}
function consume<T>(id: string, fetcher: () => Promise<T>): Promise<T> {
  const request = handoffs.get(id) as Promise<T> | undefined;
  handoffs.delete(id);
  return request ?? fetcher();
}
export function loadWorkspaceNoteBrowser(user: string, ws: string, selectedId?: string, q?: string) {
  setNavigationScope(user,ws);
  return consume(key('notes',user,ws,[selectedId ?? '',q ?? '']), () => loadNoteBrowser(ws,selectedId,q));
}
export function loadWorkspaceAgenda(user: string, ws: string, from: string, to: string) {
  setNavigationScope(user,ws);
  return consume(key('agenda',user,ws,[from,to]), () => getAgenda({workspaceId:ws,from,to}));
}
export function loadWorkspaceTasks(user: string, ws: string) {
  setNavigationScope(user,ws);
  return consume(key('tasks',user,ws,[]), () => listTasks({workspaceId:ws}));
}
export function beginNavigation(url: URL, user: string, ws: string) {
  setNavigationScope(user,ws);
  resetNavigationData();
  const add = (id: string, request: Promise<unknown>) => { handoffs.set(id,request); void request.catch(() => {}); };
  if (url.pathname === '/notes') {
    const selected = url.searchParams.get('noteId') ?? undefined;
    add(key('notes',user,ws,[selected ?? '','']),loadNoteBrowser(ws,selected));
  } else if (url.pathname === '/calendar') {
    const date = new Date(url.searchParams.get('at') ?? Date.now());
    if (!Number.isNaN(date.getTime())) {
      const bounds = buildCalendarRangeBounds(buildCalendarMonthGrid(date.getFullYear(),date.getMonth()));
      if (bounds) add(key('agenda',user,ws,[bounds.fromIso,bounds.toIso]),getAgenda({workspaceId:ws,from:bounds.fromIso,to:bounds.toIso}));
    }
  } else if (url.pathname === '/tasks') add(key('tasks',user,ws,[]),listTasks({workspaceId:ws}));
}
