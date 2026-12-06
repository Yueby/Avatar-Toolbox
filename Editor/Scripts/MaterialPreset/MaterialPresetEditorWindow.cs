using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using Yueby.Tools.AvatarToolbox.MaterialPreset;
using Yueby.Tools.AvatarToolbox.MaterialPreset.Editor.Components;
using Yueby.Tools.AvatarToolbox.MaterialPreset.Editor.Services;

namespace Yueby.Tools.AvatarToolbox.MaterialPreset.Editor
{
    public class MaterialPresetEditorWindow : EditorWindow
    {
        private const string PACKAGE_PATH = "Packages/yueby.tools.avatar-toolbox/Editor/Scripts/MaterialPreset";
        private const string MAIN_UXML = PACKAGE_PATH + "/MaterialPresetEditorWindow.uxml";
        private const string CARD_UXML = PACKAGE_PATH + "/Components/PresetCard.uxml";
        private const string FOLDER_UXML = PACKAGE_PATH + "/Components/FolderCard.uxml";
        private const string DETAIL_UXML = PACKAGE_PATH + "/Components/PresetDetailView.uxml";
        private const string MAIN_USS = PACKAGE_PATH + "/MaterialPresetEditorWindow.uss";
        private const string CARD_USS = PACKAGE_PATH + "/Components/PresetCard.uss";
        private const string FOLDER_USS = PACKAGE_PATH + "/Components/FolderCard.uss";
        private const string DETAIL_USS = PACKAGE_PATH + "/Components/PresetDetailView.uss";

        private const string WindowTitle = "材质预设";

        [MenuItem("Tools/YuebyTools/Mesh & Animation/Material Preset", false, 20)]
        public static void ShowWindow()
        {
            ShowWindow(null);
        }

        /// <summary>
        /// 打开窗口并直接指向指定管理器（供 Inspector 按钮使用）。
        /// 这里直接换绑而不走选择跟随的守卫：工具产物上的管理器是 disabled 的，
        /// 但用户主动从 Inspector 打开时应当照常展示。
        /// </summary>
        public static void ShowWindow(MaterialPresetManager manager)
        {
            var wnd = GetWindow<MaterialPresetEditorWindow>();
            wnd.minSize = new Vector2(600, 400);
            if (manager != null) wnd.SetTargetManager(manager);
            wnd.UpdateTitle();
        }

        private MaterialPresetManager _targetManager;
        private GameObject _lastTitleTarget;
        private string _lastTitleName;
        
        private VisualElement _gridViewContainer;
        private VisualElement _detailViewContainer;
        
        private PresetGridView _presetGridView;
        private PresetDetailView _presetDetailView;
        private BreadcrumbNavigation _globalBreadcrumb;
        
        private MainToolbar _gridToolbar;
        private DetailViewToolbar _detailToolbar;
        
        private VisualTreeAsset _cardTemplate;
        private VisualTreeAsset _folderTemplate;
        private VisualTreeAsset _detailTemplate;

        private PreviewService _previewService;
        private ThumbnailService _thumbnailService;
        private DataManagementService _dataService;
        private NavigationService _navigationService;
        private PresetObjectFactory _objectFactory;

        public void CreateGUI()
        {
            UnbindRootCallbacks();
            rootVisualElement.Clear();

            LoadAssets();
            SetupUI();
            FindTargetManager();
            InitializeServices();
            BindEvents();

            RefreshTargetViews();
        }

        private void LoadAssets()
        {
            var visualTree = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(MAIN_UXML);
            var styleSheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(MAIN_USS);
            _cardTemplate = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(CARD_UXML);
            _folderTemplate = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(FOLDER_UXML);
            _detailTemplate = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(DETAIL_UXML);
            
            visualTree.CloneTree(rootVisualElement);
            rootVisualElement.styleSheets.Add(styleSheet);
            
            var cardStyle = AssetDatabase.LoadAssetAtPath<StyleSheet>(CARD_USS);
            var folderStyle = AssetDatabase.LoadAssetAtPath<StyleSheet>(FOLDER_USS);
            var detailStyle = AssetDatabase.LoadAssetAtPath<StyleSheet>(DETAIL_USS);
            if (cardStyle) rootVisualElement.styleSheets.Add(cardStyle);
            if (folderStyle) rootVisualElement.styleSheets.Add(folderStyle);
            if (detailStyle) rootVisualElement.styleSheets.Add(detailStyle);
        }

        private void SetupUI()
        {
            _gridViewContainer = rootVisualElement.Q("view-grid");
            _detailViewContainer = rootVisualElement.Q("view-detail");
            var toolbarContainer = rootVisualElement.Q("toolbar-container");
            var breadcrumbContainer = rootVisualElement.Q("breadcrumb-container");
            
            _globalBreadcrumb = new BreadcrumbNavigation();
            if (breadcrumbContainer != null)
            {
                breadcrumbContainer.Add(_globalBreadcrumb);
            }
            
            _gridToolbar = new MainToolbar();
            _gridToolbar.HasAnyPreview = () => _targetManager != null && _targetManager.ActivePreviews.Count > 0;
            _detailToolbar = new DetailViewToolbar();
            _detailToolbar.HasAnyPreview = () => _targetManager != null && _targetManager.ActivePreviews.Count > 0;
            _detailToolbar.style.display = DisplayStyle.None;
            
            if (toolbarContainer != null)
            {
                toolbarContainer.Add(_gridToolbar);
                toolbarContainer.Add(_detailToolbar);
            }

            var oldScroll = _gridViewContainer.Q("grid-scroll");
            if (oldScroll != null) oldScroll.RemoveFromHierarchy();

            _presetGridView = new PresetGridView();
            _presetGridView.Initialize(_cardTemplate, _folderTemplate, _gridToolbar, _globalBreadcrumb);
            _gridViewContainer.Add(_presetGridView);

            _presetDetailView = new PresetDetailView();
            _presetDetailView.Initialize(_detailTemplate, _detailToolbar);
            _detailViewContainer.Add(_presetDetailView);
        }

        private void InitializeServices()
        {
            _objectFactory = new PresetObjectFactory(_targetManager);
            _previewService = new PreviewService(_targetManager, _presetGridView, _objectFactory);
            _thumbnailService = new ThumbnailService(_targetManager, _presetGridView, _objectFactory);
            _dataService = new DataManagementService(_targetManager, _presetGridView, _previewService);
            _navigationService = new NavigationService(
                _targetManager,
                _gridViewContainer,
                _detailViewContainer,
                _gridToolbar,
                _detailToolbar,
                _presetGridView,
                _presetDetailView,
                _globalBreadcrumb,
                _previewService
            );
        }

        private void BindEvents()
        {
            _globalBreadcrumb.OnNavigate += _navigationService.NavigateToPath;
            _globalBreadcrumb.OnDropToFolder += _dataService.MoveItemToFolder;
            
            _presetGridView.OnOpenDetail += _navigationService.SwitchToDetailView;
            _presetGridView.OnCreatePreview += _previewService.CreatePreview;
            _presetGridView.OnCreateObject += _objectFactory.CreateObject;
            _presetGridView.OnCreateFolderObjects += _objectFactory.CreateFolderObjects;
            _presetGridView.OnDestroyPreview += _previewService.DestroyPreview;
            _presetGridView.OnApply += _objectFactory.ApplyGroup;
            _presetGridView.OnDelete += _dataService.DeleteGroup;
            _presetGridView.OnRename += _dataService.RenameGroup;
            _presetGridView.OnCaptureThumbnail += _thumbnailService.CaptureThumbnailWithDialog;
            _presetGridView.OnLocatePreview += _previewService.LocatePreview;
            _presetGridView.OnReorder += _dataService.ReorderItems;
            
            _presetGridView.OnFolderOpen += folder => _presetGridView.NavigateToFolder(folder);
            _presetGridView.OnFolderDelete += _dataService.DeleteFolder;
            _presetGridView.OnFolderRename += _dataService.RenameFolder;
            _presetGridView.OnFolderPreviewToggle += _previewService.ToggleFolderPreviews;
            _presetGridView.OnDropToFolder += _dataService.MoveItemToFolder;
            
            _presetGridView.OnClearPreviews += _previewService.ClearAllPreviews;
            _presetGridView.OnKeepPreviews += _previewService.KeepAllPreviews;
            _presetGridView.OnPreviewToggle += _previewService.TogglePreviews;
            
            _presetGridView.OnNavigationChanged += (folder, path) => {
                if (_gridViewContainer.style.display != DisplayStyle.None)
                {
                    _globalBreadcrumb.SetPath(path);
                }
            };

            _presetDetailView.OnBreadcrumbUpdate += _navigationService.UpdateBreadcrumbForDetailView;
            
            _detailToolbar.OnPreviewToggle += (isOn) => {
                if (isOn) _previewService.CreatePreview(_navigationService.CurrentEditingGroup);
                else _previewService.DestroyPreview(_navigationService.CurrentEditingGroup);
            };
            _detailToolbar.OnApply += () => _objectFactory.ApplyGroup(_navigationService.CurrentEditingGroup);
            _detailToolbar.OnCaptureThumbnail += () => _thumbnailService.CaptureThumbnailWithDialog(_navigationService.CurrentEditingGroup);
            _detailToolbar.OnClearPreviews += _previewService.ClearAllPreviews;
            _detailToolbar.OnKeepPreviews += _previewService.KeepAllPreviews;
            
            rootVisualElement.RegisterCallback<DragUpdatedEvent>(OnRootDragUpdated);
            rootVisualElement.RegisterCallback<DragPerformEvent>(OnRootDragPerform);
        }

        private void UnbindRootCallbacks()
        {
            rootVisualElement.UnregisterCallback<DragUpdatedEvent>(OnRootDragUpdated);
            rootVisualElement.UnregisterCallback<DragPerformEvent>(OnRootDragPerform);
        }

        private void OnRootDragUpdated(DragUpdatedEvent evt)
        {
            if (evt.target is VisualElement ve && !_presetGridView.Contains(ve) && _presetGridView != ve)
            {
                _presetGridView.OnDragUpdated(evt);
            }
        }

        private void OnRootDragPerform(DragPerformEvent evt)
        {
            if (evt.target is VisualElement ve && !_presetGridView.Contains(ve) && _presetGridView != ve)
            {
                _presetGridView.OnDragPerform(evt);
            }
        }

        private void OnEnable()
        {
            Undo.undoRedoPerformed += OnUndoRedo;
            Selection.selectionChanged += OnSelectionChanged;
            EditorApplication.hierarchyChanged += UpdateTitle;

            if (_targetManager == null) FindTargetManager();
            if (_targetManager != null && _previewService != null) 
            {
                _previewService.ValidatePreviews();
                _previewService.RepositionPreviews();
            }
        }

        private void OnDisable()
        {
            Undo.undoRedoPerformed -= OnUndoRedo;
            Selection.selectionChanged -= OnSelectionChanged;
            EditorApplication.hierarchyChanged -= UpdateTitle;
            UnbindRootCallbacks();
        }

        /// <summary>选中变化时跟随切换目标管理器</summary>
        private void OnSelectionChanged()
        {
            var manager = ResolveManager(Selection.activeGameObject);

            // 选中对象不属于任何管理器时保留当前目标，免得在场景里点来点去就丢掉上下文；
            // 但当前目标已被销毁则重新解析一个
            if (manager == null)
            {
                if (_targetManager != null) return;
                manager = FindEnabledManagerInScene();
            }

            SetTargetManager(manager);
        }

        /// <summary>
        /// 从选中对象逐级向上找管理器，只认 enabled 的。
        /// 工具生成的对象（预览副本 / 新建副本）上的管理器恒为 disabled（见 PresetObjectFactory），
        /// 必须跳过——否则点一次「预览」就会把窗口目标切到那个临时副本上。
        /// </summary>
        private static MaterialPresetManager ResolveManager(GameObject selected)
        {
            for (var t = selected != null ? selected.transform : null; t != null; t = t.parent)
            {
                var manager = t.GetComponent<MaterialPresetManager>();
                if (manager != null && manager.enabled) return manager;
            }

            return null;
        }

        private static MaterialPresetManager FindEnabledManagerInScene()
        {
            foreach (var manager in FindObjectsOfType<MaterialPresetManager>())
            {
                if (manager.enabled) return manager;
            }

            return null;
        }

        /// <summary>换绑目标管理器：先把新目标同步到所有服务，再统一刷新视图与状态</summary>
        private void SetTargetManager(MaterialPresetManager manager)
        {
            // 用 ReferenceEquals 而非 ==：这里需要区分「已销毁的旧目标」和「null」，
            // Unity 重载的 == 会把两者判为相等，从而漏掉标题与网格的更新
            if (ReferenceEquals(_targetManager, manager)) return;

            _targetManager = manager;

            // CreateGUI 还没跑完时只记录目标，稍后由 RefreshTargetViews 统一同步
            if (_previewService == null) return;

            // 顺序要紧：RefreshTargetViews 里的 SwitchToGridView 是拿服务的 manager 重建网格的
            _objectFactory.SetManager(manager);
            _previewService.SetManager(manager);
            _thumbnailService.SetManager(manager);
            _dataService.SetManager(manager);
            _navigationService.SetManager(manager);

            RefreshTargetViews();
        }

        /// <summary>把当前目标的数据与状态刷到视图上（网格 / 导航 / 标题 / 预览）</summary>
        private void RefreshTargetViews()
        {
            if (_presetGridView == null) return;

            _gridToolbar.ClearSearch();

            // 内部会用新目标重建网格，并顺带把文件夹路径重置到根目录
            _navigationService.SwitchToGridView();

            if (_targetManager != null)
            {
                _previewService.ValidatePreviews();
                _previewService.RepositionPreviews();
            }

            UpdateTitle();
        }

        /// <summary>标题栏显示当前管理器所在 GameObject 的名字，悬停显示完整层级路径</summary>
        private void UpdateTitle()
        {
            var go = _targetManager != null ? _targetManager.gameObject : null;
            var goName = go != null ? go.name : null;

            // 缓存比对：hierarchyChanged 触发很频繁，避免无谓地重设 titleContent
            if (_lastTitleTarget == go && _lastTitleName == goName) return;
            _lastTitleTarget = go;
            _lastTitleName = goName;

            titleContent = go != null
                ? new GUIContent($"{WindowTitle} - {goName}", GetHierarchyPath(go.transform))
                : new GUIContent(WindowTitle, "未在场景中找到 MaterialPresetManager");
        }

        private static string GetHierarchyPath(Transform transform)
        {
            var path = transform.name;
            for (var t = transform.parent; t != null; t = t.parent)
                path = t.name + "/" + path;
            return path;
        }

        private void OnUndoRedo()
        {
            if (_targetManager != null && _presetGridView != null)
            {
                _presetGridView.Refresh(_targetManager);
                
                if (_navigationService != null && _navigationService.CurrentEditingGroup != null && _detailViewContainer.style.display == DisplayStyle.Flex)
                {
                    if (!_targetManager.GetAllGroups().Contains(_navigationService.CurrentEditingGroup))
                    {
                        _navigationService.SwitchToGridView();
                    }
                    else
                    {
                        _presetDetailView.Bind(_navigationService.CurrentEditingGroup, _targetManager);
                        _navigationService.UpdateBreadcrumbForDetailView(_navigationService.CurrentEditingGroup);
                    }
                }
                else if (_navigationService != null)
                {
                    _navigationService.UpdateBreadcrumbForGridView();
                }
            }
        }

        private void FindTargetManager()
        {
            _targetManager = ResolveManager(Selection.activeGameObject);

            if (_targetManager == null)
                _targetManager = FindEnabledManagerInScene();
        }
    }
}
