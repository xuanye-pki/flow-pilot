import { useCallback, useEffect, useMemo, useRef, useState, type KeyboardEvent, type MouseEvent } from 'react';
import { useTranslation } from 'react-i18next';
import Divider from '@mui/material/Divider';
import IconButton from '@mui/material/IconButton';
import List from '@mui/material/List';
import ListItem from '@mui/material/ListItem';
import ListItemButton from '@mui/material/ListItemButton';
import ListItemIcon from '@mui/material/ListItemIcon';
import ListItemText from '@mui/material/ListItemText';
import Menu from '@mui/material/Menu';
import MenuItem from '@mui/material/MenuItem';
import Popover from '@mui/material/Popover';
import Tooltip from '@mui/material/Tooltip';
import AssessmentOutlinedIcon from '@mui/icons-material/AssessmentOutlined';
import ChevronLeftIcon from '@mui/icons-material/ChevronLeft';
import ChevronRightIcon from '@mui/icons-material/ChevronRight';
import CloseIcon from '@mui/icons-material/Close';
import KeyboardArrowDownIcon from '@mui/icons-material/KeyboardArrowDown';
import LockOutlinedIcon from '@mui/icons-material/LockOutlined';
import PushPinIcon from '@mui/icons-material/PushPin';
import PushPinOutlinedIcon from '@mui/icons-material/PushPinOutlined';
import { spacing } from '../shared/tokens/designTokens';

export interface TabStripDocument {
  readonly key: string;
  readonly title: string;
  readonly dirty?: boolean;
  readonly readOnly?: boolean;
}

export interface WorkbenchTabStripProps<TDocument extends TabStripDocument> {
  documents: readonly TDocument[];
  activeKey: string;
  pinnedKeys: readonly string[];
  onActivate: (document: TDocument, restoreEditorFocus?: boolean) => void;
  onClose: (document: TDocument) => void;
  onTogglePin: (key: string) => void;
  onCloseOthers: (keepKey: string) => void;
}

interface ScrollState {
  overflowing: boolean;
  canScrollLeft: boolean;
  canScrollRight: boolean;
}

interface ContextMenuState<TDocument extends TabStripDocument> {
  document: TDocument;
  top: number;
  left: number;
}

const SCROLL_STEP = 220;

function prefersReducedMotion() {
  return typeof window !== 'undefined' && typeof window.matchMedia === 'function'
    ? window.matchMedia('(prefers-reduced-motion: reduce)').matches
    : false;
}

function attachHorizontalWheel(element: HTMLElement | null, onScrolled?: () => void) {
  if (!element) return () => {};
  const handleWheel = (event: WheelEvent) => {
    if (element.scrollWidth <= element.clientWidth) return;
    const delta = Math.abs(event.deltaX) > Math.abs(event.deltaY) ? event.deltaX : event.deltaY;
    if (delta === 0) return;
    event.preventDefault();
    element.scrollLeft += delta;
    onScrolled?.();
  };
  element.addEventListener('wheel', handleWheel, { passive: false });
  return () => element.removeEventListener('wheel', handleWheel);
}

/**
 * Document tab strip combining Option A (hidden native scrollbar, overflow scroll buttons,
 * edge fades, wheel horizontal scrolling, and an open-documents popover) with pinned tabs.
 */
export function WorkbenchTabStrip<TDocument extends TabStripDocument>({
  documents,
  activeKey,
  pinnedKeys,
  onActivate,
  onClose,
  onTogglePin,
  onCloseOthers,
}: WorkbenchTabStripProps<TDocument>) {
  const { t } = useTranslation('shell');
  const trackRef = useRef<HTMLDivElement>(null);
  const pinnedTrackRef = useRef<HTMLDivElement>(null);
  const leftScrollRef = useRef<HTMLButtonElement>(null);
  const rightScrollRef = useRef<HTMLButtonElement>(null);
  const popoverPaperRef = useRef<HTMLDivElement>(null);
  const pendingFocusTabKeyRef = useRef<string | null>(null);
  const [scrollState, setScrollState] = useState<ScrollState>({
    overflowing: false,
    canScrollLeft: false,
    canScrollRight: false,
  });
  const [menuAnchor, setMenuAnchor] = useState<HTMLElement | null>(null);
  const popoverSelection = useRef<TDocument | null>(null);
  const [contextMenu, setContextMenu] = useState<ContextMenuState<TDocument> | null>(null);

  const pinnedSet = useMemo(() => new Set(pinnedKeys), [pinnedKeys]);
  const pinnedDocuments = useMemo(
    () => documents.filter((document) => pinnedSet.has(document.key)),
    [documents, pinnedSet],
  );
  const unpinnedDocuments = useMemo(
    () => documents.filter((document) => !pinnedSet.has(document.key)),
    [documents, pinnedSet],
  );
  const orderedDocuments = useMemo(
    () => [...pinnedDocuments, ...unpinnedDocuments],
    [pinnedDocuments, unpinnedDocuments],
  );

  const updateOverflow = useCallback(() => {
    const track = trackRef.current;
    if (!track) return;
    const mountedArrowsWidth = leftScrollRef.current && rightScrollRef.current
      ? ((leftScrollRef.current.offsetWidth + rightScrollRef.current.offsetWidth) || spacing.documentTab.scrollButtonWidth * 2)
      : 0;
    const overflowing = track.scrollWidth - (track.clientWidth + mountedArrowsWidth) > 1;
    if (!overflowing && track.scrollLeft !== 0) {
      track.scrollLeft = 0;
    }
    const maxScroll = Math.max(0, track.scrollWidth - track.clientWidth);
    const next: ScrollState = {
      overflowing,
      canScrollLeft: overflowing && track.scrollLeft > 1,
      canScrollRight: overflowing && track.scrollLeft < maxScroll - 1,
    };
    setScrollState((current) => (
      current.overflowing === next.overflowing
      && current.canScrollLeft === next.canScrollLeft
      && current.canScrollRight === next.canScrollRight
        ? current
        : next
    ));
  }, []);

  const scrollTabIntoView = useCallback((key: string) => {
    const doc = trackRef.current?.ownerDocument ?? pinnedTrackRef.current?.ownerDocument;
    const activeTab = doc?.getElementById(`tab-${key}`)?.closest('.wb-tab');
    if (activeTab && typeof activeTab.scrollIntoView === 'function') {
      activeTab.scrollIntoView({
        behavior: prefersReducedMotion() ? 'auto' : 'smooth',
        block: 'nearest',
        inline: 'nearest',
      });
    }
    updateOverflow();
  }, [updateOverflow]);

  useEffect(() => {
    updateOverflow();
  }, [unpinnedDocuments, pinnedDocuments.length, updateOverflow]);

  useEffect(() => {
    const track = trackRef.current;
    if (!track) return;

    const observer = typeof ResizeObserver !== 'undefined' ? new ResizeObserver(updateOverflow) : null;
    observer?.observe(track);
    window.addEventListener('resize', updateOverflow);
    const detachWheel = attachHorizontalWheel(track, updateOverflow);

    return () => {
      observer?.disconnect();
      window.removeEventListener('resize', updateOverflow);
      detachWheel();
    };
  }, [updateOverflow]);

  useEffect(() => attachHorizontalWheel(pinnedTrackRef.current), [pinnedDocuments.length]);

  useEffect(() => {
    scrollTabIntoView(activeKey);
  }, [activeKey, pinnedSet, scrollTabIntoView]);

  useEffect(() => {
    const paper = popoverPaperRef.current;
    if (menuAnchor && paper && paper.ownerDocument.activeElement === paper.ownerDocument.body) {
      paper.focus();
    }
  }, [documents.length, menuAnchor]);

  useEffect(() => {
    const targetKey = pendingFocusTabKeyRef.current;
    if (!targetKey || contextMenu !== null) return;
    pendingFocusTabKeyRef.current = null;
    const doc = trackRef.current?.ownerDocument ?? pinnedTrackRef.current?.ownerDocument;
    doc?.getElementById(`tab-${targetKey}`)?.focus();
    scrollTabIntoView(targetKey);
  }, [contextMenu, documents, pinnedKeys, scrollTabIntoView]);

  function scrollTrack(delta: number) {
    const track = trackRef.current;
    if (!track) return;
    if (typeof track.scrollBy === 'function') {
      track.scrollBy({ left: delta, behavior: prefersReducedMotion() ? 'auto' : 'smooth' });
    } else {
      track.scrollLeft += delta;
    }
    updateOverflow();
  }

  function handleTabKeys(event: KeyboardEvent<HTMLButtonElement>, index: number) {
    if (orderedDocuments.length === 0) return;
    const nextIndex = {
      ArrowLeft: (index + orderedDocuments.length - 1) % orderedDocuments.length,
      ArrowRight: (index + 1) % orderedDocuments.length,
      Home: 0,
      End: orderedDocuments.length - 1,
    }[event.key];
    if (nextIndex === undefined) return;
    event.preventDefault();
    const next = orderedDocuments[nextIndex];
    onActivate(next);
    event.currentTarget.ownerDocument.getElementById(`tab-${next.key}`)?.focus();
  }

  function openContextMenu(event: MouseEvent<HTMLButtonElement>, document: TDocument) {
    event.preventDefault();
    setContextMenu({ document, top: event.clientY, left: event.clientX });
  }

  function hasOtherUnpinned(keepKey: string) {
    return unpinnedDocuments.some((document) => document.key !== keepKey);
  }

  function renderTab(document: TDocument, index: number, pinned: boolean) {
    const { key, title, dirty, readOnly } = document;
    const selected = key === activeKey;
    return (
      <div
        className="wb-tab"
        data-selected={selected}
        data-pinned={pinned}
        data-dirty={dirty || undefined}
        data-readonly={readOnly || undefined}
        key={key}
      >
        <button
          type="button"
          id={`tab-${key}`}
          role="tab"
          aria-selected={selected}
          aria-controls={`panel-${key}`}
          tabIndex={selected ? 0 : -1}
          title={readOnly ? t('tabs.readOnlyTitle', { title }) : dirty ? t('tabs.dirtyTitle', { title }) : title}
          // Pointer activation can return to the last editor field. Keep keyboard focus
          // in the tab strip so users can continue navigating with arrows.
          onClick={(event) => onActivate(document, event.detail > 0)}
          onKeyDown={(event) => handleTabKeys(event, index)}
          onContextMenu={(event) => openContextMenu(event, document)}
        >
          {readOnly ? (
            <LockOutlinedIcon className="wb-tab-readonly" fontSize="inherit" aria-hidden="true" />
          ) : (
            <AssessmentOutlinedIcon fontSize="inherit" />
          )}
          <span className="wb-tab-label">{title}</span>
          {dirty && <span className="wb-tab-dirty" aria-hidden="true" title={t('tabs.unsavedIndicator')} />}
        </button>
        {pinned ? (
          <IconButton
            aria-label={t('tabs.unpinNamed', { title })}
            title={t('tabs.unpin')}
            onClick={() => {
              pendingFocusTabKeyRef.current = key;
              onTogglePin(key);
            }}
          >
            <PushPinIcon fontSize="inherit" />
          </IconButton>
        ) : (
          <IconButton aria-label={t('tabs.closeNamed', { title })} title={t('tabs.close')} onClick={() => onClose(document)}>
            <CloseIcon fontSize="inherit" />
          </IconButton>
        )}
      </div>
    );
  }

  const contextIsPinned = contextMenu ? pinnedSet.has(contextMenu.document.key) : false;

  return (
    <div className="wb-tabbar">
      <div className="wb-tabs" role="tablist" aria-label={t('tabs.listAriaLabel')}>
        {pinnedDocuments.length > 0 && (
          <div ref={pinnedTrackRef} className="wb-tabs-pinned" data-sole={unpinnedDocuments.length === 0}>
            {pinnedDocuments.map((document, index) => renderTab(document, index, true))}
          </div>
        )}
        {scrollState.overflowing && (
          <IconButton
            ref={leftScrollRef}
            className="wb-tab-scroll"
            tabIndex={-1}
            disabled={!scrollState.canScrollLeft}
            aria-label={t('tabs.scrollLeft')}
            onClick={() => scrollTrack(-SCROLL_STEP)}
          >
            <ChevronLeftIcon fontSize="small" />
          </IconButton>
        )}
        <div className="wb-tabs-viewport">
          <div className="wb-tabs-fade wb-tabs-fade-left" data-visible={scrollState.canScrollLeft} aria-hidden="true" />
          <div ref={trackRef} className="wb-tabs-track" onScroll={updateOverflow}>
            {unpinnedDocuments.map((document, index) => renderTab(document, pinnedDocuments.length + index, false))}
          </div>
          <div className="wb-tabs-fade wb-tabs-fade-right" data-visible={scrollState.canScrollRight} aria-hidden="true" />
        </div>
        {scrollState.overflowing && (
          <IconButton
            ref={rightScrollRef}
            className="wb-tab-scroll"
            tabIndex={-1}
            disabled={!scrollState.canScrollRight}
            aria-label={t('tabs.scrollRight')}
            onClick={() => scrollTrack(SCROLL_STEP)}
          >
            <ChevronRightIcon fontSize="small" />
          </IconButton>
        )}
      </div>

      <div className="wb-tabbar-end">
        <Tooltip title={t('tabs.allOpenTabs')} disableInteractive>
          <IconButton
            className="wb-tabbar-menu-btn"
            aria-label={t('tabs.allOpenTabs')}
            aria-haspopup="dialog"
            aria-expanded={Boolean(menuAnchor)}
            onClick={(event) => setMenuAnchor(event.currentTarget)}
          >
            <span className="wb-tabbar-count">{documents.length}</span>
            <KeyboardArrowDownIcon fontSize="inherit" />
          </IconButton>
        </Tooltip>
      </div>

      <Popover
        anchorEl={menuAnchor}
        open={Boolean(menuAnchor)}
        onClose={() => setMenuAnchor(null)}
        anchorOrigin={{ vertical: 'bottom', horizontal: 'right' }}
        transformOrigin={{ vertical: 'top', horizontal: 'right' }}
        slotProps={{
          transition: {
            onExited: () => {
              const target = popoverSelection.current;
              popoverSelection.current = null;
              // Let the popover release its focus trap before returning to the editor.
              if (target) onActivate(target, true);
            },
          },
          paper: {
            ref: popoverPaperRef,
            role: 'dialog',
            'aria-label': t('tabs.allOpenTabs'),
            sx: {
              minWidth: 240,
              maxWidth: 340,
              maxHeight: 360,
              '--wb-space-xs': `${spacing.xs}px`,
              '--wb-space-sm': `${spacing.sm}px`,
              '--wb-tab-action': `${spacing.documentTab.iconButtonSize}px`,
            },
          },
        }}
      >
        <List dense disablePadding className="wb-tab-popover-list">
          {orderedDocuments.map((document) => {
            const isPinned = pinnedSet.has(document.key);
            return (
              <ListItem key={document.key} disablePadding className="wb-tab-menu-row">
                <ListItemButton
                  selected={document.key === activeKey}
                  onClick={() => {
                    popoverSelection.current = document;
                    setMenuAnchor(null);
                    scrollTabIntoView(document.key);
                  }}
                >
                  <ListItemIcon sx={{ minWidth: 26 }}>
                    {isPinned
                      ? <PushPinIcon fontSize="inherit" color="primary" />
                      : <AssessmentOutlinedIcon fontSize="inherit" />}
                  </ListItemIcon>
                  <ListItemText
                    primary={document.title}
                    slotProps={{ primary: { noWrap: true, variant: 'body2' } }}
                  />
                </ListItemButton>
                <div className="wb-tab-menu-actions">
                  <IconButton
                    aria-label={isPinned ? t('tabs.unpinNamed', { title: document.title }) : t('tabs.pinNamed', { title: document.title })}
                    title={isPinned ? t('tabs.unpin') : t('tabs.pinTab')}
                    onClick={() => onTogglePin(document.key)}
                  >
                    {isPinned ? <PushPinIcon fontSize="inherit" /> : <PushPinOutlinedIcon fontSize="inherit" />}
                  </IconButton>
                  {!isPinned && (
                    <IconButton
                      aria-label={t('tabs.closeFromListNamed', { title: document.title })}
                      title={t('tabs.close')}
                      onClick={() => onClose(document)}
                    >
                      <CloseIcon fontSize="inherit" />
                    </IconButton>
                  )}
                </div>
              </ListItem>
            );
          })}
          {hasOtherUnpinned(activeKey) && <Divider component="li" />}
          {hasOtherUnpinned(activeKey) && (
            <ListItem disablePadding>
              <ListItemButton
                onClick={() => {
                  setMenuAnchor(null);
                  onCloseOthers(activeKey);
                }}
              >
                <ListItemText
                  primary={t('tabs.closeOtherUnpinned')}
                  slotProps={{ primary: { variant: 'body2' } }}
                />
              </ListItemButton>
            </ListItem>
          )}
        </List>
      </Popover>

      <Menu
        disableRestoreFocus
        open={contextMenu !== null}
        onClose={() => {
          if (contextMenu) pendingFocusTabKeyRef.current = contextMenu.document.key;
          setContextMenu(null);
        }}
        anchorReference="anchorPosition"
        anchorPosition={contextMenu ? { top: contextMenu.top, left: contextMenu.left } : undefined}
      >
        {contextMenu && (
          <MenuItem
            onClick={() => {
              pendingFocusTabKeyRef.current = contextMenu.document.key;
              onTogglePin(contextMenu.document.key);
              setContextMenu(null);
            }}
          >
            {contextIsPinned ? t('tabs.unpinTab') : t('tabs.pinTab')}
          </MenuItem>
        )}
        {contextMenu && !contextIsPinned && (
          <MenuItem
            onClick={() => {
              const target = contextMenu.document;
              pendingFocusTabKeyRef.current = null;
              setContextMenu(null);
              onClose(target);
            }}
          >
            {t('tabs.close')}
          </MenuItem>
        )}
        {contextMenu && (
          <MenuItem
            disabled={!hasOtherUnpinned(contextMenu.document.key)}
            onClick={() => {
              const keepKey = contextMenu.document.key;
              pendingFocusTabKeyRef.current = null;
              setContextMenu(null);
              onCloseOthers(keepKey);
            }}
          >
            {t('tabs.closeOtherUnpinned')}
          </MenuItem>
        )}
      </Menu>
    </div>
  );
}
