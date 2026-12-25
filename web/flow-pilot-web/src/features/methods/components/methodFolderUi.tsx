import { FormTextField } from '../../../shared/ui/form';
import Box from '@mui/material/Box';
import Button from '@mui/material/Button';
import List from '@mui/material/List';
import ListItem from '@mui/material/ListItem';
import ListItemButton from '@mui/material/ListItemButton';
import Typography from '@mui/material/Typography';
import { getActiveLocale, i18n } from '../../../shared/i18n';
import FolderOutlinedIcon from '@mui/icons-material/FolderOutlined';
import type { MethodFolder } from '../api/methodApi';
import { readRecentFolders, type FolderId } from '../domain/methodFolderPreferences';

import { methodFoldersKey } from '../api/methodQueries';
export { methodFoldersKey };

export function folderChain(folders: MethodFolder[], folderId: FolderId): MethodFolder[] {
  const index = new Map(folders.map((folder) => [folder.folderId, folder]));
  const visited = new Set<string>();
  const chain: MethodFolder[] = [];
  for (let id = folderId; id !== null && !visited.has(id);) {
    const folder = index.get(id);
    if (!folder) break;
    visited.add(id);
    chain.unshift(folder);
    id = folder.parentFolderId ?? null;
  }
  return chain;
}

export function folderPath(folders: MethodFolder[], id: FolderId) {
  const chain = folderChain(folders, id);
  if (id !== null && chain.length === 0) return i18n.t('methods:folderUi.folderUnavailable');
  return [chain[0]?.parentFolderId ? i18n.t('methods:folderUi.parentUnavailable') : i18n.t('methods:folderUi.libraryRoot'), ...chain.map((part) => part.name)].join(' / ');
}

interface FolderPickerState {
  folders: MethodFolder[];
  destination: FolderId | undefined;
  current: FolderId | undefined;
  filter: string;
  setFilter: (value: string) => void;
  select: (id: FolderId) => void;
  disabledReason?: (id: FolderId) => string | undefined;
  showPath: boolean;
  rootLabel?: string;
}

// Compose existing controls; the owning dialog handles the save and the selected destination.
export function renderFolderPicker(state: FolderPickerState) {
  const { folders, destination, current, select, filter, setFilter, disabledReason, showPath, rootLabel } = state;
  const terms = filter.trim().toLocaleLowerCase().split(/\s+/).filter(Boolean);
  const choices = [null, ...folders.map((folder) => folder.folderId)].map((id) => ({
    id, path: id === null && rootLabel ? rootLabel : folderPath(folders, id), reason: disabledReason?.(id),
  })).filter(({ path }) => terms.every((term) => path.toLocaleLowerCase().includes(term)))
    .sort((left, right) => left.path.localeCompare(right.path, getActiveLocale(), { numeric: true }));
  const quickIds = terms.length ? [] : Array.from(new Set([current, ...readRecentFolders()]))
    .filter((id): id is FolderId => id !== undefined)
    .filter((id) => choices.some((choice) => choice.id === id && !choice.reason)).slice(0, 4);
  const quick = quickIds.flatMap((id) => choices.filter((choice) => choice.id === id));
  const rest = choices.filter((choice) => !quickIds.includes(choice.id));
  const selectedOutsideFilter = destination !== undefined && !choices.some((choice) => choice.id === destination);
  const heading = (text: string) => <Typography component="li" variant="caption" sx={{ display: 'block', px: 2, py: 0.5, bgcolor: 'action.hover' }}>{text}</Typography>;
  const row = ({ id, path, reason }: typeof choices[number], prioritize = false) => (
    <ListItem key={id ?? 'root'} disablePadding>
      <ListItemButton selected={destination === id} disabled={Boolean(reason)} onClick={() => select(id)}
        aria-pressed={destination === id} sx={{ py: 0.5, gap: 1, alignItems: 'flex-start', '&.Mui-disabled': { opacity: 1, color: 'text.secondary' } }}>
        <FolderOutlinedIcon fontSize="small" color="action" />
        <Box sx={{ minWidth: 0, flex: 1 }}>
          <Typography variant="body2" sx={{ overflowWrap: 'anywhere' }}>{path}</Typography>
          {reason && <Typography variant="caption" color="text.secondary">{reason}</Typography>}
        </Box>
        {prioritize && <Typography variant="caption" color="text.secondary" sx={{ flexShrink: 0 }}>{id === current ? i18n.t('methods:folderUi.current') : i18n.t('methods:folderUi.recent')}</Typography>}
      </ListItemButton>
    </ListItem>
  );
  return (
    <>
      <FormTextField size="small" label={i18n.t('methods:folderUi.filterLabel')} value={filter} onChange={(event) => setFilter(event.target.value)}
        onKeyDown={(event) => { if (event.key === 'Enter' && !event.nativeEvent.isComposing) event.preventDefault(); }} />
      {showPath && destination !== undefined ? (
        <Box aria-label={i18n.t('methods:folderUi.fullPathLabel')} sx={{ minHeight: 0, flex: 1, overflow: 'auto', border: 1, borderColor: 'divider', p: 1, overflowWrap: 'anywhere' }}>
          <Typography variant="body2">{folderPath(folders, destination)}</Typography>
        </Box>
      ) : <List dense disablePadding aria-label={i18n.t('methods:folderUi.targetFoldersLabel')} sx={{ minHeight: 0, flex: 1, overflow: 'auto', border: 1, borderColor: 'divider' }}>
        {quick.length > 0 && <>
          {heading(i18n.t('methods:folderUi.currentAndRecent'))}
          {quick.map((choice) => row(choice, true))}
          {rest.length > 0 && heading(i18n.t('methods:folderUi.otherFolders'))}
        </>}
        {rest.map((choice) => row(choice))}
        {choices.length === 0 && <Typography component="li" variant="body2" color="text.secondary" sx={{ p: 1 }}>{i18n.t('methods:folderUi.noMatchingFolders')}</Typography>}
      </List>}
      {selectedOutsideFilter && !showPath && <Typography variant="caption" color="text.secondary">{i18n.t('methods:folderUi.selectedOutsideFilter')}</Typography>}
    </>
  );
}

export function renderFolderDestination(folders: MethodFolder[], destination: FolderId | undefined, label: string, showPath: boolean, onTogglePath: () => void, rootLabel = i18n.t('methods:folderUi.libraryRoot')) {
  const parts = destination === undefined ? [] : [destination === null ? rootLabel : i18n.t('methods:folderUi.libraryRoot'), ...folderChain(folders, destination).map((entry) => entry.name)];
  const showDetails = parts.length > 1;
  return (
    <Box sx={{ flex: 1, minWidth: 0, pr: 1, display: 'flex', gap: 1, alignItems: 'flex-start' }}>
      <FolderOutlinedIcon fontSize="small" color="action" />
      <Box sx={{ minWidth: 0 }}>
        <Box sx={{ display: 'flex', alignItems: 'center', gap: 0.5 }}>
          <Typography variant="caption" color="text.secondary">{label}</Typography>
          {showDetails && <Button size="small" onClick={onTogglePath} sx={{ p: 0, minWidth: 0 }}>
            {showPath ? i18n.t('methods:folderUi.backToList') : i18n.t('methods:folderUi.viewFullPath')}
          </Button>}
        </Box>
        <Typography role="status" variant="body2" component="div" sx={{ overflowWrap: 'anywhere', minHeight: '3lh' }}>
          {parts.length === 0 ? i18n.t('methods:folderUi.noFolderSelected') : <>
            {parts.length > 1 && <Box component="span" color="text.secondary" sx={{ display: 'block', overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' }}>
              {parts.slice(0, -1).join(' / ')} /{' '}
            </Box>}
            <Box component="strong" sx={{ display: '-webkit-box', WebkitLineClamp: 2, WebkitBoxOrient: 'vertical', overflow: 'hidden' }}>
              {parts.at(-1)}
            </Box>
          </>}
        </Typography>
      </Box>
    </Box>
  );
}
