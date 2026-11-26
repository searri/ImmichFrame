<script lang="ts">
	import { onDestroy, untrack } from 'svelte';
	import { mdiDelete, mdiImageOffOutline, mdiPlus, mdiRefresh } from '@mdi/js';
	import { Alert, Button, HelperText, Icon, IconButton, Input, LoadingSpinner } from '@immich/ui';
	import type { ServerAccountSettings } from '$lib/immichFrameApi';
	import * as adminApi from '$lib/services/admin';

	interface Props {
		account: ServerAccountSettings;
	}

	let { account }: Props = $props();

	const guidPattern = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

	const allAssetIds = $derived(account.excludedAssets ?? []);
	const validAssetIds = $derived(allAssetIds.filter((assetId) => guidPattern.test(assetId)));
	const invalidAssetIds = $derived(allAssetIds.filter((assetId) => !guidPattern.test(assetId)));

	let newAssetId = $state('');
	let inputError = $state<string | null>(null);
	let selectedId = $state('');
	let loading = $state(false);
	let error = $state<string | null>(null);
	let imageUrl = $state<string | null>(null);
	let refreshTick = $state(0);

	// Keep the object URL outside reactive $state so revoking it inside loadPreview
	// never registers a dependency that re-triggers the preview $effect.
	let activeBlobUrl: string | null = null;
	let requestGeneration = 0;

	const previewTarget = $derived(
		selectedId && guidPattern.test(selectedId)
			? {
					assetId: selectedId,
					serverUrl: account.immichServerUrl ?? '',
					apiKey: account.apiKey ?? '',
					apiKeyFile: account.apiKeyFile ?? '',
					tick: refreshTick
				}
			: null
	);

	function revokeActiveBlobUrl() {
		if (activeBlobUrl) {
			URL.revokeObjectURL(activeBlobUrl);
			activeBlobUrl = null;
		}
		imageUrl = null;
	}

	function addAsset(event: SubmitEvent) {
		event.preventDefault();
		const trimmed = newAssetId.trim();
		if (!trimmed) {
			inputError = 'Enter an asset ID.';
			return;
		}
		if (!guidPattern.test(trimmed)) {
			inputError = 'Not a valid ID (expected a UUID).';
			return;
		}

		const existing = validAssetIds.find((id) => id.toLowerCase() === trimmed.toLowerCase());
		if (existing) {
			selectedId = existing;
			newAssetId = '';
			inputError = null;
			return;
		}

		account.excludedAssets = [...allAssetIds, trimmed];
		selectedId = trimmed;
		newAssetId = '';
		inputError = null;
	}

	function removeAsset(assetId: string) {
		account.excludedAssets = allAssetIds.filter((id) => id !== assetId);
	}

	function clearInvalidIds() {
		account.excludedAssets = validAssetIds;
	}

	async function loadPreview(assetId: string, signal: AbortSignal) {
		const generation = ++requestGeneration;
		revokeActiveBlobUrl();
		error = null;

		if (!assetId) {
			loading = false;
			return;
		}

		if (!account.immichServerUrl || (!account.apiKey && !account.apiKeyFile)) {
			error = 'Enter Immich server URL and API key (or API key file) above to preview images.';
			loading = false;
			return;
		}

		loading = true;
		try {
			const snapshot = $state.snapshot(account) as ServerAccountSettings;
			const response = await adminApi.previewAccountAsset(snapshot, assetId, signal);
			if (signal.aborted || generation !== requestGeneration) return;

			if (response.status === 200) {
				const nextUrl = URL.createObjectURL(response.data);
				activeBlobUrl = nextUrl;
				imageUrl = nextUrl;
			} else if (response.status === 404) {
				error = 'Asset was not found on the Immich server.';
			} else {
				const detail = await adminApi.readErrorDetail(response.data);
				if (signal.aborted || generation !== requestGeneration) return;
				error = detail || 'Could not load image preview.';
			}
		} catch (err: unknown) {
			if (signal.aborted || (err instanceof DOMException && err.name === 'AbortError')) {
				return;
			}
			if (generation === requestGeneration) {
				error = 'Could not load image preview.';
			}
		} finally {
			if (!signal.aborted && generation === requestGeneration) {
				loading = false;
			}
		}
	}

	$effect(() => {
		if (validAssetIds.length === 0) {
			if (selectedId !== '') {
				selectedId = '';
			}
		} else if (!validAssetIds.includes(selectedId)) {
			selectedId = validAssetIds[0];
		}
	});

	$effect(() => {
		const target = previewTarget;
		const controller = new AbortController();

		untrack(() => {
			void loadPreview(target?.assetId ?? '', controller.signal);
		});

		return () => {
			controller.abort();
		};
	});

	onDestroy(() => {
		requestGeneration++;
		revokeActiveBlobUrl();
	});
</script>

<div class="mt-4 flex flex-col gap-3">
	<div class="flex flex-col gap-2 sm:flex-row sm:items-center sm:justify-between">
		<div>
			<h4 class="text-base font-semibold text-gray-900 dark:text-gray-100">Blocked photos</h4>
			<p class="text-xs text-gray-500 dark:text-gray-400">
				Manage excluded asset IDs and preview blocklisted images for this account.
			</p>
		</div>

		<div class="flex items-center gap-2">
			<div class="text-xs text-gray-500 dark:text-gray-400">
				{validAssetIds.length} blocked
			</div>
			{#if selectedId}
				<Button
					leadingIcon={mdiRefresh}
					variant="outline"
					color="secondary"
					size="small"
					{loading}
					onclick={() => refreshTick++}
				>
					Refresh preview
				</Button>
			{/if}
		</div>
	</div>

	<form class="flex flex-col gap-1" onsubmit={addAsset}>
		<div class="flex items-center gap-2">
			<div class="relative flex-1">
				<Input
					placeholder="Enter asset ID (UUID)…"
					value={newAssetId}
					oninput={(e) => {
						newAssetId = e.currentTarget.value;
						if (inputError) inputError = null;
					}}
				/>
			</div>
			<Button type="submit" leadingIcon={mdiPlus} variant="outline" color="secondary" size="small">
				Add
			</Button>
		</div>
		{#if inputError}
			<HelperText color="danger">{inputError}</HelperText>
		{/if}
	</form>

	<div
		class="overflow-hidden rounded-md border border-gray-200 dark:border-gray-700 bg-white dark:bg-gray-900"
	>
		<div
			class="grid grid-cols-1 sm:grid-cols-[minmax(0,1fr)_minmax(0,1.25fr)] items-center border-b border-gray-200 dark:border-gray-700 bg-gray-50 dark:bg-gray-800/60 text-xs font-semibold uppercase tracking-wider text-gray-500 dark:text-gray-400"
		>
			<div class="px-4 py-2.5">Blocklisted IDs</div>
			<div class="hidden sm:block border-l border-gray-200 dark:border-gray-700 px-4 py-2.5">
				Image Preview
			</div>
		</div>

		<div
			class="grid grid-cols-1 sm:grid-cols-[minmax(0,1fr)_minmax(0,1.25fr)] divide-y sm:divide-y-0 sm:divide-x divide-gray-200 dark:divide-gray-700"
		>
			<div class="max-h-72 min-h-64 divide-y divide-gray-100 overflow-y-auto dark:divide-gray-800">
				{#each validAssetIds as assetId (assetId)}
					{@const isSelected = selectedId === assetId}
					<div
						class="flex items-center justify-between gap-2 px-3 py-2 transition-colors {isSelected
							? 'bg-gray-100 dark:bg-gray-800/80'
							: 'hover:bg-gray-50/80 dark:hover:bg-gray-800/40'}"
					>
						<button
							type="button"
							class="min-w-0 flex-1 text-left"
							onclick={() => (selectedId = assetId)}
						>
							<span
								class="block truncate font-mono text-xs {isSelected
									? 'font-semibold text-gray-900 dark:text-gray-100'
									: 'text-gray-700 dark:text-gray-300'}"
								title={assetId}
							>
								{assetId}
							</span>
						</button>
						<IconButton
							icon={mdiDelete}
							variant="ghost"
							color="danger"
							size="small"
							aria-label={`Remove ${assetId} from blocklist`}
							title="Remove from blocklist"
							onclick={() => removeAsset(assetId)}
						/>
					</div>
				{:else}
					<div
						class="flex h-full min-h-64 items-center justify-center p-6 text-center text-sm text-gray-500 dark:text-gray-400"
					>
						No blocked photos yet. Add an asset ID above to block and preview it.
					</div>
				{/each}
			</div>

			<div
				class="flex min-h-64 flex-col items-center justify-center gap-3 bg-gray-50/40 p-4 dark:bg-gray-950/20"
			>
				{#if !selectedId}
					<div
						class="flex flex-col items-center gap-2 text-center text-gray-400 dark:text-gray-500"
					>
						<Icon icon={mdiImageOffOutline} size="2rem" />
						<p class="text-sm text-gray-500 dark:text-gray-400">
							Select a blocklisted ID to preview its image.
						</p>
					</div>
				{:else if loading}
					<div class="flex flex-col items-center gap-2">
						<LoadingSpinner size="medium" />
						<p class="text-sm text-gray-500 dark:text-gray-400">Loading preview…</p>
					</div>
				{:else if error}
					<div class="flex w-full max-w-sm flex-col items-center gap-3 text-center">
						<Alert color="danger" size="small">{error}</Alert>
						<Button
							leadingIcon={mdiRefresh}
							variant="outline"
							color="secondary"
							size="small"
							onclick={() => refreshTick++}
						>
							Retry
						</Button>
					</div>
				{:else if imageUrl}
					<img
						src={imageUrl}
						alt={`Preview of blocked asset ${selectedId}`}
						class="max-h-60 max-w-full rounded object-contain shadow-sm"
					/>
					<p
						class="w-full truncate text-center font-mono text-xs text-gray-500 dark:text-gray-400"
						title={selectedId}
					>
						{selectedId}
					</p>
				{/if}
			</div>
		</div>
	</div>

	{#if invalidAssetIds.length > 0}
		<div
			class="flex flex-col gap-2 rounded-md border border-amber-200 bg-amber-50 p-3 text-xs text-amber-800 dark:border-amber-900 dark:bg-amber-950/30 dark:text-amber-200 sm:flex-row sm:items-center sm:justify-between"
		>
			<div>
				Saved entries that are not valid UUIDs:
				<span class="font-medium">{invalidAssetIds.length} invalid</span>. These are excluded from
				previews and will be preserved unless cleared.
			</div>
			<Button variant="outline" color="secondary" size="small" onclick={clearInvalidIds}>
				Clear invalid IDs
			</Button>
		</div>
	{/if}
</div>
